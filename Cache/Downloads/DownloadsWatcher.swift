import CoreServices
import Foundation
import Observation

/// Keeps the Downloads shelf in step with the Downloads folder.
///
/// The shelf is a live view of the folder, newest first, the way the Dock's
/// Downloads stack orders it. Nothing is copied or stored: a file moved out
/// in the Finder leaves the shelf, and downloads made while Cache was not
/// running are there when it starts.
///
/// The folder is listed once when watching starts. After that FSEvents names
/// each file that changes, and only those are looked at again — the folder is
/// never re-read on a timer.
@MainActor
@Observable
final class DownloadsWatcher {
    enum Status: Equatable {
        case off
        case connecting(URL)
        case watching(URL)
        /// macOS privacy settings are keeping Cache out of the folder.
        case needsAccess(URL)
        case folderMissing(URL)

        var folder: URL? {
            switch self {
            case .off: nil
            case .connecting(let url), .watching(let url), .needsAccess(let url), .folderMissing(let url): url
            }
        }
    }

    private(set) var status: Status = .off
    /// The newest downloads, newest first — at most `shelfLimit` of them.
    private(set) var items: [DownloadItem] = []
    /// How many older things the folder holds than the shelf shows.
    private(set) var overflow = 0
    /// The folder has been listed at least once, so an empty shelf really is empty.
    private(set) var isReady = false
    /// How far along each download is, by its path on disk, as the browser
    /// reports it — the same reports the Finder draws its progress bars from.
    private(set) var reportedProgress: [String: Double] = [:]

    /// A download finished. Called once per file, for files that are new —
    /// not for the backlog already in the folder, and not for a file renamed
    /// in the Finder.
    @ObservationIgnored var onArrival: ((DownloadItem) -> Void)?

    @ObservationIgnored private let settings: AppSettings

    @ObservationIgnored private var stream: FSEventStreamRef?
    @ObservationIgnored private var folder: URL?
    @ObservationIgnored private var folderPath = ""
    @ObservationIgnored private var isProbing = false
    @ObservationIgnored private var recheckTimer: Timer?
    @ObservationIgnored private var scanGeneration = 0
    @ObservationIgnored private var lastFullScan = Date.distantPast

    /// Everything in the folder, by its path on disk.
    @ObservationIgnored private var entries: [String: DownloadItem] = [:]
    @ObservationIgnored private var pending: [String: DispatchWorkItem] = [:]
    @ObservationIgnored private var settling: [String: DispatchWorkItem] = [:]
    /// Downloads already announced, so a file touched again isn't news twice.
    @ObservationIgnored private var announced: Set<String> = []
    /// Downloads seen while the browser was still writing them. Whenever one
    /// of these turns up finished, it has just arrived — however long ago the
    /// download began.
    @ObservationIgnored private var seenInProgress: Set<String> = []

    @ObservationIgnored private var progressSubscriber: Any?
    @ObservationIgnored private var progressObservations: [ObjectIdentifier: NSKeyValueObservation] = [:]

    /// Enough to scroll back through a few days of downloads, few enough
    /// that the strip stays light.
    static let shelfLimit = 100
    /// Only files added to the folder this recently can be announced.
    private static let arrivalWindow: TimeInterval = 15 * 60
    /// A file written to this recently may still be being written.
    private static let settleTime: TimeInterval = 0.8
    /// How often to look again for a folder that is blocked or missing.
    private static let recheckInterval: TimeInterval = 5

    init(settings: AppSettings) {
        self.settings = settings
    }

    // MARK: - Lifecycle

    /// Start, stop or re-point to match the settings. Cheap when nothing has
    /// changed, so it is safe to call often.
    func sync() {
        guard settings.showsDownloads else {
            stop()
            status = .off
            entries.removeAll()
            if !items.isEmpty { items = [] }
            overflow = 0
            isReady = false
            return
        }
        // A permission prompt may be on screen; don't stack another probe.
        guard !isProbing else { return }

        let desired = Self.resolvedFolder(settings: settings)
        if case .watching(let url) = status, url == desired, stream != nil { return }
        connect(to: desired)
    }

    func stop() {
        detach()
        folder = nil
        stopRecheckTimer()
    }

    /// Lists the whole folder again if it has been a while — a safety net
    /// under FSEvents, run as the panel opens. One listing, off the main
    /// thread, and the shelf only changes if the folder did.
    func refreshIfStale() {
        guard case .watching = status, Date().timeIntervalSince(lastFullScan) > 60 else { return }
        rescan(announcing: true)
    }

    /// Drops files Cache has just sent to the Trash, without waiting for
    /// FSEvents to report it — so their cards don't flash back for a moment.
    func forget(_ paths: [String]) {
        for path in paths { entries[path] = nil }
        publish()
    }

    func progress(for item: DownloadItem) -> Double? {
        item.progress ?? reportedProgress[item.url.path] ?? reportedProgress[item.id]
    }

    // MARK: - Connecting

    /// Checks access off the main thread: the first touch of the Downloads
    /// folder is what makes macOS ask for permission, and that call blocks
    /// until the user answers.
    private func connect(to desired: URL) {
        detach()
        folder = desired
        // Re-checking a folder already known to be blocked keeps its status,
        // so the notch doesn't flicker every few seconds while it waits.
        if status.folder != desired {
            status = .connecting(desired)
            isReady = false
        }
        isProbing = true

        DispatchQueue.global(qos: .utility).async {
            let access = FolderAccess.probe(desired)
            let path = FolderAccess.canonicalPath(of: desired)
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self.finishConnecting(to: desired, access: access, path: path) }
            }
        }
    }

    private func finishConnecting(to desired: URL, access: FolderAccess.Result, path: String) {
        isProbing = false
        guard folder == desired, settings.showsDownloads else { return }
        folderPath = path

        switch access {
        case .readable:
            guard attach() else {
                status = .folderMissing(desired)
                startRecheckTimer()
                return
            }
            stopRecheckTimer()
            if status != .watching(desired) {
                NSLog("Cache: watching \(desired.path) for downloads")
            }
            status = .watching(desired)
            subscribeToProgress()
            // What is already there is the backlog, not news.
            rescan(announcing: false)
        case .denied:
            status = .needsAccess(desired)
            startRecheckTimer()
        case .missing:
            status = .folderMissing(desired)
            startRecheckTimer()
        }
    }

    private func startRecheckTimer() {
        guard recheckTimer == nil else { return }
        let timer = Timer(timeInterval: Self.recheckInterval, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.sync() }
        }
        timer.tolerance = 1
        RunLoop.main.add(timer, forMode: .common)
        recheckTimer = timer
    }

    private func stopRecheckTimer() {
        recheckTimer?.invalidate()
        recheckTimer = nil
    }

    // MARK: - FSEvents

    private func attach() -> Bool {
        var context = FSEventStreamContext(
            version: 0,
            info: Unmanaged.passUnretained(self).toOpaque(),
            retain: nil,
            release: nil,
            copyDescription: nil
        )

        let callback: FSEventStreamCallback = { _, info, count, paths, flags, _ in
            guard let info else { return }
            let watcher = Unmanaged<DownloadsWatcher>.fromOpaque(info).takeUnretainedValue()
            let list = Unmanaged<CFArray>.fromOpaque(paths).takeUnretainedValue() as NSArray
            var events: [(path: String, flags: FSEventStreamEventFlags)] = []
            events.reserveCapacity(count)
            for index in 0..<count {
                if let path = list[index] as? String { events.append((path, flags[index])) }
            }
            // The stream is scheduled on the main queue, so this is the main thread.
            MainActor.assumeIsolated { watcher.handle(events) }
        }

        let flags = FSEventStreamCreateFlags(
            kFSEventStreamCreateFlagFileEvents
                | kFSEventStreamCreateFlagUseCFTypes
                | kFSEventStreamCreateFlagNoDefer
                | kFSEventStreamCreateFlagWatchRoot
        )

        guard let stream = FSEventStreamCreate(
            kCFAllocatorDefault,
            callback,
            &context,
            [folderPath] as CFArray,
            FSEventStreamEventId(kFSEventStreamEventIdSinceNow),
            0.2,
            flags
        ) else { return false }

        FSEventStreamSetDispatchQueue(stream, DispatchQueue.main)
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
        pending.values.forEach { $0.cancel() }
        pending.removeAll()
        settling.values.forEach { $0.cancel() }
        settling.removeAll()
        unsubscribeFromProgress()
    }

    private func handle(_ events: [(path: String, flags: FSEventStreamEventFlags)]) {
        var touched: Set<String> = []

        for event in events {
            let flags = Int(event.flags)

            // The folder itself was moved or deleted — look for it again.
            if flags & kFSEventStreamEventFlagRootChanged != 0 {
                connect(to: Self.resolvedFolder(settings: settings))
                return
            }
            // Events were coalesced or dropped; list the folder again.
            if flags & (kFSEventStreamEventFlagMustScanSubDirs | kFSEventStreamEventFlagUserDropped | kFSEventStreamEventFlagKernelDropped) != 0 {
                rescan(announcing: true)
                return
            }
            // A change deep inside a folder, or inside Safari's download
            // bundle, is a change to that item on the shelf.
            if let item = topLevelPath(containing: event.path) { touched.insert(item) }
        }

        for path in touched { schedule(path) }
    }

    private func topLevelPath(containing path: String) -> String? {
        let prefix = folderPath.hasSuffix("/") ? folderPath : folderPath + "/"
        guard path.hasPrefix(prefix),
              let name = path.dropFirst(prefix.count).split(separator: "/", maxSplits: 1).first
        else { return nil }
        return prefix + name
    }

    /// Looks at a changed item shortly — once per burst of changes, so a
    /// file written in thousands of small pieces is read a few times a
    /// second rather than thousands of times.
    private func schedule(_ path: String) {
        guard pending[path] == nil else { return }
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.inspect(path) }
        }
        pending[path] = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25, execute: work)
    }

    private func inspect(_ path: String) {
        pending[path] = nil
        guard stream != nil else { return }

        DispatchQueue.global(qos: .utility).async {
            let item = DownloadItem.read(at: URL(fileURLWithPath: path))
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self.apply(item, at: path) }
            }
        }
    }

    private func apply(_ item: DownloadItem?, at path: String) {
        guard stream != nil else { return }
        let previous = entries[path]
        entries[path] = item
        if item != previous { publish() }
        if let item { consider(item, at: path) }
    }

    // MARK: - Arrivals

    private func consider(_ item: DownloadItem, at path: String) {
        if item.isInProgress {
            seenInProgress.insert(item.id)
            // Cancelled downloads never finish; forget them now and then.
            if seenInProgress.count > 500 { seenInProgress.formIntersection(entries.values.map(\.id)) }
            return
        }
        guard !announced.contains(item.id) else { return }

        // New to the folder: just finished in the browser, or added lately.
        // An old file renamed in the Finder is neither.
        let finishedDownloading = seenInProgress.contains(item.id)
        guard finishedDownloading || Date().timeIntervalSince(item.addedAt) < Self.arrivalWindow else { return }

        // Something writing straight into the folder — curl, a chat app —
        // may not be done. Wait until the file has been still for a moment.
        let still = Date().timeIntervalSince(item.modifiedAt)
        if still < Self.settleTime {
            settle(path, after: Self.settleTime - still + 0.1)
            return
        }

        announced.insert(item.id)
        seenInProgress.remove(item.id)
        if announced.count > 2_000 { announced = Set(entries.values.map(\.id)) }
        onArrival?(item)
    }

    private func settle(_ path: String, after delay: TimeInterval) {
        settling[path]?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated {
                self?.settling[path] = nil
                self?.inspect(path)
            }
        }
        settling[path] = work
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work)
    }

    // MARK: - Listing

    /// Lists the whole folder off the main thread. Only the latest listing
    /// counts, if two overlap.
    private func rescan(announcing: Bool) {
        guard stream != nil else { return }
        scanGeneration += 1
        let generation = scanGeneration
        let base = URL(fileURLWithPath: folderPath, isDirectory: true)
        lastFullScan = Date()

        DispatchQueue.global(qos: .utility).async {
            let found = Self.listing(of: base)
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    guard generation == self.scanGeneration, self.stream != nil else { return }
                    let known = Set(self.entries.keys)
                    self.entries = found
                    self.isReady = true
                    self.publish()

                    if announcing {
                        for (path, item) in found where !known.contains(path) { self.consider(item, at: path) }
                    } else {
                        self.announced = Set(found.values.map(\.id))
                        self.seenInProgress = Set(found.values.filter(\.isInProgress).map(\.id))
                    }
                }
            }
        }
    }

    private nonisolated static func listing(of folder: URL) -> [String: DownloadItem] {
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: folder.path) else { return [:] }
        var found: [String: DownloadItem] = [:]
        for name in names {
            let url = folder.appendingPathComponent(name)
            if let item = DownloadItem.read(at: url) { found[url.path] = item }
        }
        return found
    }

    /// Folds the entries into the shelf: one card per download — a browser's
    /// placeholder and its partial file share one — newest first.
    private func publish() {
        var byID: [String: DownloadItem] = [:]
        for item in entries.values {
            // While a partial file exists, it speaks for the download.
            if let existing = byID[item.id], existing.isInProgress { continue }
            byID[item.id] = item
        }

        let sorted = byID.values.sorted {
            $0.addedAt != $1.addedAt ? $0.addedAt > $1.addedAt : $0.name.localizedStandardCompare($1.name) == .orderedAscending
        }
        let shelf = Array(sorted.prefix(Self.shelfLimit))
        if shelf != items { items = shelf }
        let more = sorted.count - shelf.count
        if more != overflow { overflow = more }
    }

    // MARK: - Progress reports

    /// Browsers publish an `NSProgress` for each download in the folder;
    /// subscribing is how the Finder and the Dock draw their progress bars.
    private func subscribeToProgress() {
        unsubscribeFromProgress()
        guard !folderPath.isEmpty else { return }
        // The folder's real path: reports name files by it, and a folder
        // reached through a symlink would hear nothing.
        let folder = URL(fileURLWithPath: folderPath, isDirectory: true)

        progressSubscriber = Progress.addSubscriber(forFileURL: folder) { [weak self] progress in
            // Which file it is about travels in `userInfo`; the `fileURL`
            // property comes across empty in the subscriber's copy.
            let url = progress.userInfo[.fileURLKey] as? URL ?? progress.fileURL
            let path = url.map { FolderAccess.canonicalPath(of: $0) }
            let key = ObjectIdentifier(progress)
            let observation = progress.observe(\.fractionCompleted, options: [.initial, .new]) { progress, _ in
                let fraction = progress.fractionCompleted
                DispatchQueue.main.async {
                    MainActor.assumeIsolated { self?.report(fraction, for: path) }
                }
            }
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self?.progressObservations[key] = observation }
            }
            return {
                DispatchQueue.main.async {
                    MainActor.assumeIsolated {
                        self?.progressObservations[key]?.invalidate()
                        self?.progressObservations[key] = nil
                        self?.report(nil, for: path)
                    }
                }
            }
        }
    }

    private func unsubscribeFromProgress() {
        if let progressSubscriber { Progress.removeSubscriber(progressSubscriber) }
        progressSubscriber = nil
        progressObservations.values.forEach { $0.invalidate() }
        progressObservations.removeAll()
        if !reportedProgress.isEmpty { reportedProgress.removeAll() }
    }

    private func report(_ fraction: Double?, for path: String?) {
        guard let path else { return }
        guard let fraction, fraction.isFinite else {
            reportedProgress[path] = nil
            return
        }
        // Reports arrive with every chunk; redraw for visible steps only.
        if let old = reportedProgress[path], abs(old - fraction) < 0.005 { return }
        reportedProgress[path] = min(max(fraction, 0), 1)
    }

    // MARK: - Locations

    /// The user's choice in Settings, or the Downloads folder.
    static func resolvedFolder(settings: AppSettings) -> URL {
        if let custom = settings.downloadsFolderPath, !custom.isEmpty {
            return URL(fileURLWithPath: custom, isDirectory: true).standardizedFileURL
        }
        return FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0].standardizedFileURL
    }
}
