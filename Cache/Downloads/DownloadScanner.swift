import CoreServices
import Foundation
import UniformTypeIdentifiers

/// The file-system half of the downloads watcher: one FSEvents stream over
/// the home folder and every local disk, read on a queue of its own.
///
/// A render or a build can write thousands of files a minute. Each one is
/// turned away here in a few microseconds — hidden folders, packages and
/// files without the marks of a download never reach the main thread. What
/// gets through is a download that has finished, one still arriving, or a
/// remembered download that has left its place.
///
/// A download is recognised three ways: by the marks most apps write onto
/// what they download; by where apps that mark nothing save (Downloads,
/// ChatGPT's outputs, folders named in Settings); and, for AI images saved
/// anywhere, by the Content Credentials inside them.
final class DownloadScanner: @unchecked Sendable {
    struct Places: Equatable, Sendable {
        /// Watched with everything under them. Real paths, as FSEvents reports them.
        var roots: [String]
        /// Where apps that mark nothing save what they download.
        var folders: [FolderRule]
        /// Never watched: far too busy, and nothing is downloaded into them.
        var excluded: [String]
    }

    /// A folder where anything new counts as a download, marked or not —
    /// because the app saving into it writes no marks: ChatGPT, video
    /// downloaders, the apps the user names in Settings.
    struct FolderRule: Equatable, Sendable {
        /// Real path, as FSEvents reports it.
        var path: String
        /// Who saved it, when the file itself doesn't say.
        var app: String?
        /// Only files somewhere inside a folder of this name — ChatGPT keeps
        /// finished images in "outputs" and its working files beside them.
        var within: String?
        /// Only these kinds; nil takes everything but working files.
        var kinds: Set<DownloadKind>?
        /// Downloads itself takes every file: whatever lands there was fetched.
        var takesEverything: Bool

        func covers(_ path: String) -> Bool {
            guard path.hasPrefix(self.path + "/") else { return false }
            guard let within else { return true }
            return path.dropFirst(self.path.count).split(separator: "/").dropLast().contains { $0 == within }
        }

        func accepts(kind: DownloadKind, extension ext: String) -> Bool {
            if takesEverything { return true }
            if DownloadScanner.workingFileExtensions.contains(ext) { return false }
            return kinds?.contains(kind) ?? (kind != .other)
        }
    }

    struct Found: Sendable {
        let url: URL
        let marks: DownloadMarks
        let size: Int
        let modifiedAt: Date
        let kind: DownloadKind
        /// From the folder rule, for files that name no app of their own.
        let app: String?
        /// The folder rule that caught it, if one did.
        let folder: String?
    }

    struct Report: Sendable {
        var found: [Found] = []
        /// Downloads still arriving, by path — nil where one has gone.
        var partials: [String: DownloadItem?] = [:]
        /// Remembered files no longer at their path: moved, renamed or deleted.
        var gone: [String] = []

        var isEmpty: Bool { found.isEmpty && partials.isEmpty && gone.isEmpty }
    }

    /// Called on the main queue.
    var deliver: ((Report) -> Void)?

    private let places: Places
    private let queue = DispatchQueue(label: "com.sagarmohansingh.cache.download-scanner", qos: .utility)

    // Everything below is touched only on `queue`.
    private var stream: FSEventStreamRef?
    private var pending: Set<String> = []
    private var isBatchScheduled = false
    /// Files still being written, and how many times they've been looked at.
    private var looks: [String: Int] = [:]
    /// Where downloads seen arriving will finish, so the finished file counts
    /// even when its app writes no marks.
    private var arriving: [String: Date] = [:]
    /// Paths of remembered downloads, so only those are reported gone.
    private var knownPaths: Set<String> = []

    /// A marked file counts only if it was downloaded this recently — a copy
    /// of last month's download, made today, is not a new download.
    private static let freshness: TimeInterval = 2 * 3_600
    /// Unmarked files in a download folder count only if put there this recently.
    private static let newInFolder: TimeInterval = 10 * 60
    /// A file written in place may take this long to arrive.
    private static let longestWrite = 3_600

    /// An app's notes to itself, not something it made for you.
    static let workingFileExtensions: Set<String> = [
        "txt", "json", "py", "js", "ts", "html", "htm", "css", "md", "csv", "log", "xml",
        "yml", "yaml", "plist", "sh", "swift",
    ]
    /// A file written to this recently may still be being written.
    private static let settleTime: TimeInterval = 0.8

    private static let skippedFolders: Set<String> = ["node_modules", "DerivedData", "Pods"]
    /// Folders that are really one document or app. Their insides are never downloads.
    private static let packageSuffixes = [
        ".app", ".bundle", ".framework", ".photoslibrary", ".fcpbundle", ".xcodeproj", ".xcassets", ".lrdata",
    ]

    private static let interestingEvents = kFSEventStreamEventFlagItemCreated
        | kFSEventStreamEventFlagItemRenamed
        | kFSEventStreamEventFlagItemXattrMod
        | kFSEventStreamEventFlagItemRemoved

    init(places: Places) {
        self.places = places
    }

    func start() -> Bool {
        queue.sync { attach() }
    }

    func stop() {
        queue.sync { detach() }
    }

    func setKnownPaths(_ paths: Set<String>) {
        queue.async { self.knownPaths = paths }
    }

    // MARK: - FSEvents

    private func attach() -> Bool {
        guard stream == nil else { return true }
        var context = FSEventStreamContext(
            version: 0,
            info: Unmanaged.passUnretained(self).toOpaque(),
            retain: nil,
            release: nil,
            copyDescription: nil
        )

        let callback: FSEventStreamCallback = { _, info, count, paths, flags, _ in
            guard let info else { return }
            let scanner = Unmanaged<DownloadScanner>.fromOpaque(info).takeUnretainedValue()
            let list = Unmanaged<CFArray>.fromOpaque(paths).takeUnretainedValue() as NSArray
            var events: [(path: String, flags: FSEventStreamEventFlags)] = []
            events.reserveCapacity(count)
            for index in 0..<count {
                if let path = list[index] as? String { events.append((path, flags[index])) }
            }
            // The stream is scheduled on the scanner's queue, so this is that queue.
            scanner.handle(events)
        }

        let flags = FSEventStreamCreateFlags(
            kFSEventStreamCreateFlagFileEvents
                | kFSEventStreamCreateFlagUseCFTypes
                | kFSEventStreamCreateFlagNoDefer
        )

        guard let stream = FSEventStreamCreate(
            kCFAllocatorDefault,
            callback,
            &context,
            places.roots as CFArray,
            FSEventStreamEventId(kFSEventStreamEventIdSinceNow),
            0.3,
            flags
        ) else { return false }

        if !places.excluded.isEmpty {
            _ = FSEventStreamSetExclusionPaths(stream, places.excluded as CFArray)
        }
        FSEventStreamSetDispatchQueue(stream, queue)
        guard FSEventStreamStart(stream) else {
            FSEventStreamInvalidate(stream)
            FSEventStreamRelease(stream)
            return false
        }
        self.stream = stream
        return true
    }

    private func detach() {
        if let stream {
            FSEventStreamStop(stream)
            FSEventStreamInvalidate(stream)
            FSEventStreamRelease(stream)
        }
        stream = nil
        pending.removeAll()
        looks.removeAll()
        arriving.removeAll()
    }

    private func handle(_ events: [(path: String, flags: FSEventStreamEventFlags)]) {
        for event in events {
            let flags = Int(event.flags)
            guard isWatchable(event.path) else { continue }

            // Anything happening to a download in progress — growing, finishing,
            // or inside Safari's bundle — is news about that download.
            if let partial = Self.partialRoot(of: event.path) {
                pending.insert(partial)
                continue
            }
            guard flags & kFSEventStreamEventFlagItemIsFile != 0,
                  flags & Self.interestingEvents != 0
            else { continue }
            pending.insert(event.path)
        }
        scheduleBatch()
    }

    /// Not hidden, not inside a package, not in a folder of build output.
    private func isWatchable(_ path: String) -> Bool {
        guard let root = places.roots.first(where: { path.hasPrefix($0.hasSuffix("/") ? $0 : $0 + "/") }) else {
            return false
        }
        var components = path.dropFirst(root.count).split(separator: "/")
        guard let name = components.popLast(), !name.hasPrefix(".") else { return false }
        for folder in components {
            if folder.hasPrefix(".") || Self.skippedFolders.contains(String(folder)) { return false }
            if Self.packageSuffixes.contains(where: { folder.hasSuffix($0) }) { return false }
        }
        return true
    }

    /// The browser's temporary file — or Safari's bundle — that a path is,
    /// or is inside.
    private static func partialRoot(of path: String) -> String? {
        var built = ""
        for component in path.split(separator: "/") {
            built += "/" + component
            if DownloadItem.partialExtensions.contains((String(component) as NSString).pathExtension.lowercased()) {
                return built
            }
        }
        return nil
    }

    // MARK: - Looking at what changed

    /// Waits a moment, so a burst of changes to one file is one look.
    private func scheduleBatch(after delay: TimeInterval = 0.4) {
        guard !isBatchScheduled, !pending.isEmpty else { return }
        isBatchScheduled = true
        queue.asyncAfter(deadline: .now() + delay) { [weak self] in self?.runBatch() }
    }

    private func runBatch() {
        isBatchScheduled = false
        guard stream != nil else {
            pending.removeAll()
            return
        }
        let paths = pending
        pending.removeAll()
        let now = Date()
        arriving = arriving.filter { now.timeIntervalSince($0.value) < 300 }

        var report = Report()
        for path in paths {
            if DownloadItem.partialExtensions.contains((path as NSString).pathExtension.lowercased()) {
                let item = DownloadItem.readPartial(at: URL(fileURLWithPath: path))
                report.partials[path] = .some(item)
                if item != nil { arriving[(path as NSString).deletingPathExtension] = now }
                continue
            }
            if let found = inspect(path, now: now, report: &report) {
                report.found.append(found)
            }
        }

        guard !report.isEmpty else { return }
        let deliver = self.deliver
        DispatchQueue.main.async { deliver?(report) }
    }

    /// A finished download at `path`, or nil.
    private func inspect(_ path: String, now: Date, report: inout Report) -> Found? {
        var info = stat()
        guard lstat(path, &info) == 0 else {
            looks[path] = nil
            if knownPaths.contains(path) { report.gone.append(path) }
            return nil
        }
        guard (info.st_mode & S_IFMT) == S_IFREG, info.st_size > 0 else { return nil }

        let url = URL(fileURLWithPath: path)
        let ext = DownloadKind.normalizedExtension(of: url.lastPathComponent)
        let kind = DownloadKind.of(extension: ext, type: UTType(filenameExtension: ext))
        let marks = DownloadMarks(path: path)
        let born = Self.date(info.st_birthtimespec)
        let finishedArriving = arriving[path] != nil
        let markedRecently = marks.isDownload && now.timeIntervalSince(marks.date ?? born) < Self.freshness
        // The innermost: a folder added inside Downloads counts on its own.
        let rule = places.folders
            .filter { $0.covers(path) && $0.accepts(kind: kind, extension: ext) }
            .max { $0.path.count < $1.path.count }
        // Inside an app's folder but not one of its finished pieces — ChatGPT's
        // drafts and notes. Not a download, however it was made.
        let declined = rule == nil && places.folders.contains { !$0.takesEverything && path.hasPrefix($0.path + "/") }

        // New to its folder by when it was put there, not when it was made: a
        // downloader that writes elsewhere and moves the file in, or an app
        // that keeps the original's dates, still counts.
        var added: Date?
        func isRecentlyAdded() -> Bool {
            let date = added ?? Self.dateAdded(url) ?? born
            added = date
            return now.timeIntervalSince(date) < Self.newInFolder
        }
        let newInFolder = rule != nil && isRecentlyAdded()

        // An AI image saved anywhere — ChatGPT's "Download a copy" into a
        // project folder — carries no marks but names the tool that made it.
        let aiTool = kind == .image && !marks.isDownload && !declined && (newInFolder || isRecentlyAdded())
            ? ContentCredentials.aiTool(atPath: path)
            : nil
        guard finishedArriving || markedRecently || newInFolder || aiTool != nil else { return nil }

        // Browsers rename the finished file first and write their marks a
        // beat later. Give them a moment, so the card knows where it came from.
        if !marks.isDownload, looks[path, default: 0] < 3 {
            lookAgain(path, after: 0.6)
            return nil
        }

        // Something writing in place, rather than under a temporary name, may
        // not be done. Look again once the file has been still for a moment.
        let modified = Self.date(info.st_mtimespec)
        if now.timeIntervalSince(modified) < Self.settleTime {
            if looks[path, default: 0] < Self.longestWrite { lookAgain(path, after: 1) }
            return nil
        }

        looks[path] = nil
        arriving[path] = nil
        return Found(url: url, marks: marks, size: Int(info.st_size), modifiedAt: modified, kind: kind, app: aiTool ?? rule?.app, folder: rule?.path)
    }

    /// When the file was put in its folder — the Finder's Date Added.
    private static func dateAdded(_ url: URL) -> Date? {
        (try? url.resourceValues(forKeys: [.addedToDirectoryDateKey]))?.addedToDirectoryDate
    }

    private func lookAgain(_ path: String, after delay: TimeInterval) {
        looks[path, default: 0] += 1
        queue.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self else { return }
            self.pending.insert(path)
            self.scheduleBatch(after: 0)
        }
    }

    private static func date(_ time: timespec) -> Date {
        Date(timeIntervalSince1970: TimeInterval(time.tv_sec) + TimeInterval(time.tv_nsec) / 1_000_000_000)
    }
}
