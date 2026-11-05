import AppKit
import Foundation
import Observation

/// Notices every download, from any app into any folder, and remembers where
/// each one is.
///
/// What counts as a download is decided by the marks macOS writes onto
/// downloaded files (see `DownloadMarks`), not by which folder a file lands
/// in — Chrome saving into a project folder, Slack saving to the Desktop and
/// AirDrop dropping into Downloads all count. Only the location is kept,
/// never a copy, and the shelf follows a file the Finder moves.
@MainActor
@Observable
final class DownloadsWatcher {
    enum Status: Equatable {
        case off
        case starting
        case watching
        /// macOS is keeping Cache out of folders downloads often land in.
        case needsAccess([URL])
    }

    /// Where to look.
    struct Places: Equatable {
        /// Watched with everything under them: the home folder and each local disk.
        var roots: [URL]
        /// Where apps that mark nothing save what they download. Anything new
        /// inside counts, marked or not.
        var folders: [Folder]
        /// Folders macOS asks permission for. Each is touched once at the
        /// start, so the questions come together rather than mid-download.
        var protected: [URL]
        /// Never watched: far too busy, and nothing is downloaded into them.
        var excluded: [URL]
    }

    /// See `DownloadScanner.FolderRule`.
    struct Folder: Equatable {
        var url: URL
        var app: String?
        var within: String?
        var kinds: Set<DownloadKind>?
        var takesEverything = false
    }

    private(set) var status: Status = .off
    /// Downloads still arriving, then the remembered ones, newest first.
    private(set) var items: [DownloadItem] = []
    /// The shelf has been read, so an empty one really is empty.
    private(set) var isReady = false
    /// How far along each arriving download is, by its path, as its browser
    /// reports it — the same reports the Finder draws its progress bars from.
    private(set) var reportedProgress: [String: Double] = [:]
    /// Every app downloads have come from, and every folder watched for apps
    /// that name themselves nowhere — the list Settings turns on and off.
    private(set) var sources: [Source] = []

    /// How many finished downloads the notch shows.
    var rememberedCount: Int { items.lazy.filter { !$0.isInProgress }.count }

    /// A download finished. Called once per download.
    @ObservationIgnored var onArrival: ((DownloadItem) -> Void)?
    /// Set, so a test build can watch a scratch folder instead.
    @ObservationIgnored var placesOverride: (() -> Places)?

    @ObservationIgnored private let settings: AppSettings
    @ObservationIgnored private var scanner: DownloadScanner?
    @ObservationIgnored private var scannerPlaces: DownloadScanner.Places?
    @ObservationIgnored private var records: [DownloadRecord]
    /// Downloads taken off the shelf, by signature, and when — so opening a
    /// removed file, which rewrites its attributes, doesn't bring it back.
    @ObservationIgnored private var dismissed: [String: Date]
    /// Remembered downloads on a disk that is unplugged, or in a folder
    /// macOS has closed — hidden, not forgotten.
    @ObservationIgnored private var unreachable: Set<UUID> = []
    @ObservationIgnored private var partials: [String: DownloadItem] = [:]
    @ObservationIgnored private var isStarting = false
    @ObservationIgnored private var recheckTimer: Timer?
    @ObservationIgnored private var lastRefresh = Date.distantPast
    @ObservationIgnored private var volumeObservers: [NSObjectProtocol] = []
    @ObservationIgnored private var progressSubscribers: [String: Any] = [:]
    @ObservationIgnored private var progressObservations: [String: NSKeyValueObservation] = [:]

    /// The shelf remembers this many downloads; the oldest go first.
    static let recordLimit = 300
    /// How often to ask again about folders macOS has closed.
    private static let recheckInterval: TimeInterval = 5
    /// Longer than any file counts as newly downloaded, so after this a
    /// removed download could not come back anyway.
    private static let dismissalMemory: TimeInterval = 24 * 3_600

    init(settings: AppSettings) {
        self.settings = settings
        self.records = DownloadLog.load()
        let cutoff = Date().addingTimeInterval(-Self.dismissalMemory)
        self.dismissed = DownloadLog.loadDismissed().filter { $0.value > cutoff }
        rebuildSources()
    }

    // MARK: - Lifecycle

    /// Start or stop to match the settings. Cheap when nothing has changed,
    /// so it is safe to call often.
    func sync() {
        guard settings.showsDownloads else {
            stop()
            status = .off
            isReady = false
            if !items.isEmpty { items = [] }
            return
        }
        observeVolumes()
        guard !isStarting, status != .watching || scanner == nil else { return }
        start()
    }

    /// The settings changed — on, off, or the folders to watch.
    func reload() {
        guard settings.showsDownloads else {
            sync()
            return
        }
        observeVolumes()
        guard !isStarting else { return }
        start()
    }

    func stop() {
        scanner?.stop()
        scanner = nil
        scannerPlaces = nil
        partials.removeAll()
        stopRecheckTimer()
        unsubscribeFromAllProgress()
        let center = NSWorkspace.shared.notificationCenter
        volumeObservers.forEach(center.removeObserver)
        volumeObservers.removeAll()
        // Quitting: the last saves must land before the app is gone.
        DownloadLog.flush()
    }

    /// Checks every remembered download is still there — following any the
    /// Finder moved, forgetting any that were deleted. Off the main thread,
    /// run as the panel opens, at most every ten seconds.
    func refresh(force: Bool = false) {
        guard force || Date().timeIntervalSince(lastRefresh) > 10, !records.isEmpty else { return }
        lastRefresh = Date()
        let snapshot = records
        DispatchQueue.global(qos: .utility).async {
            let results = snapshot.map { record -> (UUID, Location, Int?, Date?) in
                let location = Self.locate(record)
                guard case .here(let url) = location else { return (record.id, location, nil, nil) }
                let values = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
                return (record.id, location, values?.fileSize, values?.contentModificationDate)
            }
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self.applyRefresh(results) }
            }
        }
    }

    /// Takes downloads off the shelf, for good. The files stay where they are.
    func forget(_ ids: [String]) {
        let doomed = Set(ids)
        dismiss(records.filter { doomed.contains($0.id.uuidString) })
        records.removeAll { doomed.contains($0.id.uuidString) }
        recordsChanged()
        publish()
    }

    /// Empties the shelf. Nothing on disk changes.
    func clearAll() {
        dismiss(records)
        records.removeAll()
        unreachable.removeAll()
        recordsChanged()
        publish()
    }

    /// An app was switched on or off in Settings.
    func sourcesChanged() {
        rebuildSources()
        publish()
    }

    /// A watched folder was removed in Settings: what was found in it leaves
    /// the shelf too. The files stay where they are.
    func forget(source key: String) {
        let gone = records.filter { $0.sourceKey == key }
        guard !gone.isEmpty else { return }
        dismiss(gone)
        records.removeAll { $0.sourceKey == key }
        recordsChanged()
        publish()
    }

    private func dismiss(_ gone: [DownloadRecord]) {
        guard !gone.isEmpty else { return }
        let now = Date()
        for record in gone { dismissed[record.signature] = now }
        let cutoff = now.addingTimeInterval(-Self.dismissalMemory)
        dismissed = dismissed.filter { $0.value > cutoff }
        DownloadLog.saveDismissed(dismissed)
    }

    func progress(for item: DownloadItem) -> Double? {
        item.progress ?? reportedProgress[item.url.path]
    }

    // MARK: - Starting

    private func start() {
        isStarting = true
        if status == .off { status = .starting }
        let places = placesOverride?() ?? Self.standardPlaces(extraFolders: settings.downloadFolders)

        DispatchQueue.global(qos: .utility).async {
            // The first touch of a protected folder is what makes macOS ask,
            // and that call waits for the answer — hence off the main thread.
            let denied = places.protected.filter { FolderAccess.probe($0) == .denied }
            let scannerPlaces = DownloadScanner.Places(
                roots: places.roots.map { FolderAccess.canonicalPath(of: $0) },
                folders: places.folders.map {
                    DownloadScanner.FolderRule(
                        path: FolderAccess.canonicalPath(of: $0.url),
                        app: $0.app,
                        within: $0.within,
                        kinds: $0.kinds,
                        takesEverything: $0.takesEverything
                    )
                },
                excluded: places.excluded.map { FolderAccess.canonicalPath(of: $0) }
            )
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self.finishStarting(scannerPlaces, denied: denied) }
            }
        }
    }

    private func finishStarting(_ places: DownloadScanner.Places, denied: [URL]) {
        isStarting = false
        guard settings.showsDownloads else { return }

        if scanner == nil || scannerPlaces != places {
            scanner?.stop()
            partials.removeAll()
            let scanner = DownloadScanner(places: places)
            scanner.deliver = { [weak self] report in
                MainActor.assumeIsolated { self?.apply(report) }
            }
            scanner.setKnownPaths(Set(records.map(\.path)))
            guard scanner.start() else {
                NSLog("Cache: could not start watching for downloads")
                startRecheckTimer()
                return
            }
            self.scanner = scanner
            scannerPlaces = places
            NSLog("Cache: watching \(places.roots.count) place(s) for downloads")
        }

        assignMissingSources(places)
        rebuildSources()
        status = denied.isEmpty ? .watching : .needsAccess(denied)
        if denied.isEmpty { stopRecheckTimer() } else { startRecheckTimer() }
        isReady = true
        publish()
        refresh(force: true)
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

    /// A disk came or went: watch the new set of places, and show or hide
    /// what was downloaded onto it.
    private func observeVolumes() {
        guard volumeObservers.isEmpty else { return }
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didMountNotification, NSWorkspace.didUnmountNotification] {
            volumeObservers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    guard let self, self.settings.showsDownloads, !self.isStarting else { return }
                    self.start()
                }
            })
        }
    }

    // MARK: - What the scanner found

    private func apply(_ report: DownloadScanner.Report) {
        guard scanner != nil else { return }
        var changed = false

        for (path, item) in report.partials {
            if let item {
                if partials[path] == nil { listenForProgress(in: (path as NSString).deletingLastPathComponent) }
                partials[path] = item
            } else {
                partials[path] = nil
                forgetProgress(for: path)
            }
            changed = true
        }
        if !report.partials.isEmpty { stopListeningWhereIdle() }

        for found in report.found where consider(found) {
            changed = true
        }
        if !report.gone.isEmpty { follow(report.gone) }
        if changed { publish() }
    }

    /// A new download — or a copy, move or the unpacked contents of one
    /// already on the shelf, which carry the same marks. Returns whether
    /// anything changed.
    private func consider(_ found: DownloadScanner.Found) -> Bool {
        let path = found.url.path
        let signature = found.marks.signature(name: found.url.lastPathComponent, size: found.size)

        if let index = records.firstIndex(where: { $0.path == path }) {
            // The same file again: its contents changed, or its marks arrived
            // after it did.
            var record = records[index]
            record.byteSize = found.size
            record.modifiedAt = found.modifiedAt
            if found.marks.isDownload {
                record.site = record.site ?? found.marks.site
                if record.savedBy == nil, let app = found.marks.displayApp {
                    // Its app named itself after all, so it counts under it.
                    record.savedBy = app
                    record.source = "app:" + app
                }
                record.signature = signature
            }
            guard record != records[index] else { return false }
            records[index] = record
            recordsChanged()
            return true
        }

        if let index = records.firstIndex(where: { $0.signature == signature }) {
            // Another size: the files unpacked from a downloaded archive.
            guard records[index].byteSize == found.size else { return false }
            // Still there: a copy — perhaps one dragged out of the notch.
            guard Self.presence(of: records[index].path) == .absent else { return false }
            // Gone from there: moved. The shelf follows it.
            records[index].path = path
            records[index].bookmark = Self.bookmark(for: found.url) ?? records[index].bookmark
            recordsChanged()
            return true
        }

        // Taken off the shelf already: opening it, which rewrites its
        // attributes, is not a new download.
        guard dismissed[signature] == nil else { return false }

        let savedBy = found.marks.displayApp ?? found.app
        let source = savedBy.map { "app:" + $0 } ?? found.folder.map { "folder:" + $0 } ?? "other"
        // Switched off in Settings: not shown, and not kept.
        guard !settings.hiddenDownloadSources.contains(source) else { return false }

        let record = DownloadRecord(
            id: UUID(),
            path: path,
            bookmark: Self.bookmark(for: found.url),
            kind: found.kind.rawValue,
            byteSize: found.size,
            modifiedAt: found.modifiedAt,
            downloadedAt: Date(),
            site: found.marks.site,
            savedBy: savedBy,
            signature: signature,
            source: source
        )
        records.insert(record, at: 0)
        recordsChanged()
        publish()
        onArrival?(record.item)
        return true
    }

    /// Files that left their place: moved or renamed — follow them — or
    /// deleted — forget them.
    private func follow(_ paths: [String]) {
        let gone = Set(paths)
        let affected = records.filter { gone.contains($0.path) }
        guard !affected.isEmpty else { return }
        DispatchQueue.global(qos: .utility).async {
            let results = affected.map { record -> (UUID, Location, Int?, Date?) in (record.id, Self.locate(record), nil, nil) }
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self.applyRefresh(results) }
            }
        }
    }

    private func applyRefresh(_ results: [(UUID, Location, Int?, Date?)]) {
        var changed = false
        for (id, location, size, modified) in results {
            guard let index = records.firstIndex(where: { $0.id == id }) else { continue }
            switch location {
            case .gone:
                records.remove(at: index)
                unreachable.remove(id)
                changed = true
            case .unreachable:
                if unreachable.insert(id).inserted { changed = true }
            case .here(let url):
                if unreachable.remove(id) != nil { changed = true }
                if records[index].path != url.path {
                    records[index].path = url.path
                    records[index].bookmark = Self.bookmark(for: url) ?? records[index].bookmark
                    changed = true
                }
                if let size, records[index].byteSize != size {
                    records[index].byteSize = size
                    changed = true
                }
                if let modified, records[index].modifiedAt != modified {
                    records[index].modifiedAt = modified
                    changed = true
                }
            }
        }
        guard changed else { return }
        recordsChanged()
        publish()
    }

    private func recordsChanged() {
        if records.count > Self.recordLimit { records.removeLast(records.count - Self.recordLimit) }
        DownloadLog.save(records)
        scanner?.setKnownPaths(Set(records.map(\.path)))
        rebuildSources()
    }

    private func publish() {
        let hidden = Set(settings.hiddenDownloadSources)
        let arriving = partials.values
            .filter { !hidden.contains("app:" + ($0.savedBy ?? "")) }
            .sorted { $0.addedAt > $1.addedAt }
        let saved = records
            .filter { !unreachable.contains($0.id) && !hidden.contains($0.sourceKey) }
            .map(\.item)
        let next = arriving + saved
        if next != items { items = next }
    }

    // MARK: - Sources

    /// An app downloads come from — or a folder watched for apps that name
    /// themselves nowhere — and where its downloads have landed.
    struct Source: Identifiable, Equatable {
        /// "app:Chrome", "folder:<path>" or "other" — what Settings switches.
        let id: String
        let name: String
        /// The app, for its icon.
        let app: String?
        /// The folder watched for it: Downloads, ChatGPT's, or one added in
        /// Settings.
        let folder: String?
        /// The folders its downloads are in, by name, most recent first.
        let places: [String]
        let count: Int
        /// A folder added in Settings, which can be removed again.
        let isAddedFolder: Bool

        /// A folder standing in for apps that name themselves nowhere.
        var isFolder: Bool { id.hasPrefix("folder:") }
    }

    /// Apps listed before anything has arrived from them, when installed —
    /// spelled the way their downloads name them.
    private static let usualApps: [(name: String, bundleID: String?)] = [
        ("Chrome", "com.google.Chrome"),
        ("Safari", "com.apple.Safari"),
        ("Brave", "com.brave.Browser"),
        ("Comet", "ai.perplexity.comet"),
        ("AirDrop", nil),
        ("Slack", "com.tinyspeck.slackmacgap"),
        ("WhatsApp", "net.whatsapp.WhatsApp"),
    ]

    private static let installedUsualApps: [String] = usualApps
        .filter { app in app.bundleID.map { NSWorkspace.shared.urlForApplication(withBundleIdentifier: $0) != nil } ?? true }
        .map(\.name)

    /// Downloads remembered before there was a list of sources: each counts
    /// under its app, or else the watched folder it is in.
    private func assignMissingSources(_ places: DownloadScanner.Places) {
        var changed = false
        for index in records.indices where records[index].source == nil {
            let path = records[index].path
            if let app = records[index].savedBy {
                records[index].source = "app:" + app
            } else if let rule = places.folders.filter({ path.hasPrefix($0.path + "/") }).max(by: { $0.path.count < $1.path.count }) {
                records[index].source = rule.app.map { "app:" + $0 } ?? "folder:" + rule.path
            } else {
                records[index].source = "other"
            }
            changed = true
        }
        if changed { DownloadLog.save(records) }
    }

    /// One row per source: apps alphabetically, then the watched folders,
    /// then the catch-all. ChatGPT, the Downloads folder and the usual apps
    /// are listed before anything has come from them, so they can be
    /// switched off ahead of time; one switched off stays listed, so it can
    /// be switched back on.
    private func rebuildSources() {
        let rules = scannerPlaces?.folders ?? []
        let downloadsFolder = rules.first(where: \.takesEverything)?.path
            ?? FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first?.path
        let chatGPTFolder = rules.first { $0.app == "ChatGPT" }?.path ?? Self.chatGPTFolder.path
        let addedFolders = settings.downloadFolders
        // Deep inside a watched folder — ChatGPT keeps one per chat — the
        // watched folder names the place better than the folder it is in.
        let watchedFolders = rules.filter { !$0.takesEverything }.map(\.path)

        struct Row {
            var name: String
            var app: String?
            var folder: String?
            var places: [String] = []
            var count = 0
        }
        var order: [String] = []
        var rows: [String: Row] = [:]
        func add(_ key: String) {
            guard rows[key] == nil else { return }
            if key.hasPrefix("app:") {
                let app = String(key.dropFirst(4))
                rows[key] = Row(name: app, app: app, folder: app == "ChatGPT" ? chatGPTFolder : nil)
            } else if key.hasPrefix("folder:") {
                let folder = String(key.dropFirst(7))
                let name = folder == downloadsFolder ? "Other apps in Downloads" : (folder as NSString).lastPathComponent
                rows[key] = Row(name: name, folder: folder)
            } else {
                rows[key] = Row(name: "Other downloads")
            }
            order.append(key)
        }

        add("app:ChatGPT")
        Self.installedUsualApps.forEach { add("app:" + $0) }
        if let downloadsFolder { add("folder:" + downloadsFolder) }
        addedFolders.forEach { add("folder:" + $0) }
        settings.hiddenDownloadSources.forEach(add)

        for record in records {
            let key = record.sourceKey
            add(key)
            let parent = (record.path as NSString).deletingLastPathComponent
            let place = ((watchedFolders.first { parent == $0 || parent.hasPrefix($0 + "/") } ?? parent) as NSString).lastPathComponent
            rows[key]?.count += 1
            if rows[key]?.places.contains(place) == false { rows[key]?.places.append(place) }
        }

        func rank(_ key: String) -> Int {
            if key.hasPrefix("app:") { return 0 }
            if key == "other" { return 3 }
            return key == "folder:" + (downloadsFolder ?? "") ? 2 : 1
        }
        let next = order
            .sorted { a, b in
                rank(a) != rank(b) ? rank(a) < rank(b) : rows[a]!.name.localizedStandardCompare(rows[b]!.name) == .orderedAscending
            }
            .map { key in
                let row = rows[key]!
                return Source(
                    id: key, name: row.name, app: row.app, folder: row.folder, places: row.places, count: row.count,
                    isAddedFolder: key.hasPrefix("folder:") && addedFolders.contains(String(key.dropFirst(7)))
                )
            }
        if next != sources { sources = next }
    }

    // MARK: - Finding a file again

    enum Location: Sendable {
        case here(URL)
        /// Deleted, or in the Trash.
        case gone
        /// On a disk that is unplugged, or in a folder macOS has closed.
        case unreachable
    }

    private enum Presence { case present, absent, unknown }

    nonisolated private static func locate(_ record: DownloadRecord) -> Location {
        switch presence(of: record.path) {
        case .present: return .here(URL(fileURLWithPath: record.path))
        case .unknown: return .unreachable
        case .absent: break
        }
        // Not where it was: ask the bookmark, which follows a move or rename.
        if let bookmark = record.bookmark {
            var isStale = false
            if let url = try? URL(
                resolvingBookmarkData: bookmark,
                options: [.withoutUI, .withoutMounting],
                relativeTo: nil,
                bookmarkDataIsStale: &isStale
            ) {
                let path = url.path
                if path.contains("/.Trash/") || path.contains("/.Trashes/") { return .gone }
                if presence(of: path) == .present { return .here(url) }
            }
        }
        // An unplugged disk is not a deleted file.
        return isOnMissingDisk(record.path) ? .unreachable : .gone
    }

    nonisolated private static func presence(of path: String) -> Presence {
        var info = stat()
        if lstat(path, &info) == 0 { return .present }
        return errno == ENOENT || errno == ENOTDIR ? .absent : .unknown
    }

    nonisolated private static func isOnMissingDisk(_ path: String) -> Bool {
        let parts = path.split(separator: "/", maxSplits: 2)
        guard parts.count >= 2, parts[0] == "Volumes" else { return false }
        return !FileManager.default.fileExists(atPath: "/Volumes/\(parts[1])")
    }

    /// The record an alias keeps: enough to find the file after a move.
    private static func bookmark(for url: URL) -> Data? {
        try? url.bookmarkData(options: [], includingResourceValuesForKeys: nil, relativeTo: nil)
    }

    // MARK: - Progress reports

    /// Browsers publish an `NSProgress` for each download, but only a
    /// listener on the download's own folder hears it. So the listening
    /// starts where a download is seen arriving, and stops when nothing is
    /// arriving there any more. One that joins late still hears it.
    private func listenForProgress(in folder: String) {
        guard progressSubscribers[folder] == nil else { return }
        let url = URL(fileURLWithPath: folder, isDirectory: true)

        progressSubscribers[folder] = Progress.addSubscriber(forFileURL: url) { [weak self] progress in
            // Which file it is about travels in `userInfo`; the `fileURL`
            // property comes across empty in the subscriber's copy.
            let fileURL = progress.userInfo[.fileURLKey] as? URL ?? progress.fileURL
            guard let path = fileURL.map({ FolderAccess.canonicalPath(of: $0) }) else { return nil }
            let observation = progress.observe(\.fractionCompleted, options: [.initial, .new]) { progress, _ in
                let fraction = progress.fractionCompleted
                DispatchQueue.main.async {
                    MainActor.assumeIsolated { self?.report(fraction, for: path) }
                }
            }
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    self?.progressObservations[path]?.invalidate()
                    self?.progressObservations[path] = observation
                }
            }
            return {
                DispatchQueue.main.async {
                    MainActor.assumeIsolated { self?.forgetProgress(for: path) }
                }
            }
        }
    }

    private func stopListeningWhereIdle() {
        let busy = Set(partials.keys.map { ($0 as NSString).deletingLastPathComponent })
        for (folder, token) in progressSubscribers where !busy.contains(folder) {
            Progress.removeSubscriber(token)
            progressSubscribers[folder] = nil
        }
    }

    private func forgetProgress(for path: String) {
        progressObservations.removeValue(forKey: path)?.invalidate()
        if reportedProgress[path] != nil { reportedProgress[path] = nil }
    }

    private func unsubscribeFromAllProgress() {
        progressSubscribers.values.forEach(Progress.removeSubscriber)
        progressSubscribers.removeAll()
        progressObservations.values.forEach { $0.invalidate() }
        progressObservations.removeAll()
        if !reportedProgress.isEmpty { reportedProgress.removeAll() }
    }

    private func report(_ fraction: Double, for path: String) {
        guard fraction.isFinite, partials[path] != nil else { return }
        // Reports arrive with every chunk; redraw for visible steps only.
        if let old = reportedProgress[path], abs(old - fraction) < 0.005 { return }
        reportedProgress[path] = min(max(fraction, 0), 1)
    }

    // MARK: - Places

    /// ChatGPT's desktop app saves what it makes into Documents/Codex, one
    /// folder per chat, finished work in "outputs", and marks none of it.
    nonisolated static var chatGPTFolder: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Documents/Codex", isDirectory: true)
    }

    /// The home folder, the Mac's Shared folder, and every other local,
    /// writable disk — everywhere on this Mac a download can be saved.
    nonisolated static func standardPlaces(extraFolders: [String] = []) -> Places {
        let fm = FileManager.default
        let home = fm.homeDirectoryForCurrentUser
        var roots = [home]
        let shared = URL(fileURLWithPath: "/Users/Shared", isDirectory: true)
        if fm.fileExists(atPath: shared.path) { roots.append(shared) }
        let keys: [URLResourceKey] = [.volumeIsLocalKey, .volumeIsRootFileSystemKey, .volumeIsReadOnlyKey]
        for volume in fm.mountedVolumeURLs(includingResourceValuesForKeys: keys, options: [.skipHiddenVolumes]) ?? [] {
            guard volume.path.hasPrefix("/Volumes/"),
                  let values = try? volume.resourceValues(forKeys: Set(keys)),
                  values.volumeIsLocal == true,
                  values.volumeIsRootFileSystem != true,
                  values.volumeIsReadOnly != true
            else { continue }
            roots.append(volume)
        }

        func folder(_ directory: FileManager.SearchPathDirectory) -> URL? {
            fm.urls(for: directory, in: .userDomainMask).first
        }
        let downloads = folder(.downloadsDirectory) ?? home.appendingPathComponent("Downloads")
        var folders = [
            // Everything new in Downloads and its subfolders: downloaders like
            // Red Clipper, Telegram and yt-dlp save there and mark nothing.
            Folder(url: downloads, takesEverything: true),
            // ChatGPT's finished pictures, video and documents — not its notes.
            Folder(url: chatGPTFolder, app: "ChatGPT", within: "outputs", kinds: [.image, .video, .audio, .document]),
        ]
        folders += extraFolders.map { Folder(url: URL(fileURLWithPath: $0, isDirectory: true)) }
        return Places(
            roots: roots,
            folders: folders,
            protected: [downloads, folder(.desktopDirectory), folder(.documentDirectory)].compactMap { $0 },
            excluded: [home.appendingPathComponent("Library"), home.appendingPathComponent(".Trash")]
        )
    }
}
