import Foundation

/// A download the shelf remembers: where the file is, and what it was when
/// it landed. Never a copy of the file — only its location.
///
/// Beside the path sits a bookmark, the record an alias keeps, so the shelf
/// can find the file again after it is moved or renamed in the Finder.
struct DownloadRecord: Codable, Equatable, Sendable {
    let id: UUID
    var path: String
    var bookmark: Data?
    /// A `DownloadKind` raw value.
    let kind: String
    var byteSize: Int?
    var modifiedAt: Date
    let downloadedAt: Date
    var site: String?
    var savedBy: String?
    /// What copies, moves and unpacked contents of this download share —
    /// see `DownloadMarks.signature(name:size:)`.
    var signature: String
    /// Which source it counts under, for Settings' on/off list: "app:Chrome",
    /// or "folder:<path>" for an app that names itself nowhere. Missing on
    /// downloads remembered before there was a list.
    var source: String?

    var sourceKey: String {
        source ?? savedBy.map { "app:" + $0 } ?? "other"
    }

    var item: DownloadItem {
        let url = URL(fileURLWithPath: path)
        return DownloadItem(
            id: id.uuidString,
            url: url,
            name: url.lastPathComponent,
            kind: DownloadKind(rawValue: kind) ?? .other,
            addedAt: downloadedAt,
            modifiedAt: modifiedAt,
            byteSize: byteSize,
            isInProgress: false,
            progress: nil,
            site: site,
            savedBy: savedBy
        )
    }
}

/// The remembered downloads, kept as one small JSON file beside the clip
/// store — readable, and separate from the clipboard history.
enum DownloadLog {
    static var url: URL {
        FileStorage.containerDirectory.appendingPathComponent("Downloads.json")
    }

    static func load() -> [DownloadRecord] {
        guard let data = try? Data(contentsOf: url) else { return [] }
        return (try? JSONDecoder().decode([DownloadRecord].self, from: data)) ?? []
    }

    /// Downloads taken off the shelf, by signature, and when. Kept so a
    /// removed download stays removed: opening a file rewrites its
    /// attributes, which would otherwise bring it straight back.
    static var dismissedURL: URL {
        FileStorage.containerDirectory.appendingPathComponent("DismissedDownloads.json")
    }

    static func loadDismissed() -> [String: Date] {
        guard let data = try? Data(contentsOf: dismissedURL) else { return [:] }
        return (try? JSONDecoder().decode([String: Date].self, from: data)) ?? [:]
    }

    static func saveDismissed(_ dismissed: [String: Date]) {
        write(try? JSONEncoder().encode(dismissed), to: dismissedURL)
    }

    /// One queue, so saves land in the order they were made.
    private static let queue = DispatchQueue(label: "com.sagarmohansingh.cache.download-log", qos: .utility)

    /// Encoded here, written off the main thread.
    static func save(_ records: [DownloadRecord]) {
        write(try? JSONEncoder().encode(records), to: url)
    }

    /// Waits for the saves already made — for quitting.
    static func flush() {
        queue.sync {}
    }

    private static func write(_ data: Data?, to url: URL) {
        guard let data else { return }
        queue.async {
            do {
                try data.write(to: url, options: .atomic)
            } catch {
                NSLog("Cache: could not save the downloads list — \(error.localizedDescription)")
            }
        }
    }
}
