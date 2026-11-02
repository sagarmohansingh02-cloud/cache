import Foundation
import UniformTypeIdentifiers

/// One thing in the Downloads folder, read off the disk.
///
/// A value, not a database row: the shelf is a live view of the folder, so it
/// shows whatever is there now. Move a file out in the Finder and it leaves
/// the shelf too; nothing about downloads is stored.
struct DownloadItem: Identifiable, Equatable, Sendable {
    /// The path of the finished file — or, while it downloads, the path it
    /// will have. A card keeps its place when the browser renames the
    /// finished file into place.
    let id: String
    /// Where it is on disk right now: the browser's temporary file while it
    /// downloads, the file itself after.
    let url: URL
    let name: String
    let kind: DownloadKind
    let addedAt: Date
    let modifiedAt: Date
    let byteSize: Int?
    /// How many things are inside, for a folder.
    let itemCount: Int?
    /// Still being written by the browser.
    let isInProgress: Bool
    /// 0–1, when the download says how far along it is.
    let progress: Double?
    /// The site, as the browser recorded it — "drive.google.com".
    let site: String?
    /// The app that saved it, as macOS recorded it — "Google Chrome".
    let savedBy: String?
}

extension DownloadItem {
    /// "24.3 MB" the way the Finder says it, or "12 items" for a folder.
    var sizeLabel: String? {
        if let itemCount { return itemCount == 1 ? "1 item" : "\(itemCount.formatted()) items" }
        guard let byteSize, byteSize > 0 else { return nil }
        return ByteCountFormatter.string(fromByteCount: Int64(byteSize), countStyle: .file)
    }

    /// Case- and diacritic-insensitive, like the Finder.
    func matches(_ query: String) -> Bool {
        for field in [name, site, savedBy, kind.pluralName] {
            if let field, field.localizedStandardContains(query) { return true }
        }
        return false
    }
}

// MARK: - Reading the disk (any thread)

extension DownloadItem {
    /// The names browsers download under before renaming the finished file:
    /// Chrome and its relatives, Safari's bundle, Firefox, Opera.
    nonisolated static let partialExtensions: Set<String> = ["crdownload", "download", "part", "partial", "opdownload"]

    /// Everything the shelf shows about one item, or nil for things it
    /// leaves out — hidden files and the folder's own housekeeping.
    nonisolated static func read(at url: URL) -> DownloadItem? {
        let fileName = url.lastPathComponent
        guard !fileName.hasPrefix("."), fileName != "Icon\r" else { return nil }

        let keys: Set<URLResourceKey> = [
            .isDirectoryKey, .isPackageKey, .isHiddenKey, .fileSizeKey, .contentTypeKey,
            .addedToDirectoryDateKey, .creationDateKey, .contentModificationDateKey,
        ]
        guard let values = try? url.resourceValues(forKeys: keys), values.isHidden != true else { return nil }

        let isDirectory = values.isDirectory ?? false
        let isPartial = partialExtensions.contains(url.pathExtension.lowercased())
        let finalURL = isPartial ? url.deletingPathExtension() : url
        let finalName = finalURL.lastPathComponent
        let finalExtension = DownloadKind.normalizedExtension(of: finalName)
        let isFolder = isDirectory && values.isPackage != true && !isPartial

        var byteSize = isDirectory ? nil : values.fileSize
        var progress: Double?
        if isPartial && isDirectory {
            (byteSize, progress) = safariProgress(in: url)
        }

        let type = isPartial
            ? UTType(filenameExtension: finalExtension)
            : (values.contentType ?? UTType(filenameExtension: finalExtension))
        let added = values.addedToDirectoryDate ?? values.creationDate ?? .distantPast
        let origin = DownloadOrigin(reading: url)

        return DownloadItem(
            id: finalURL.path,
            url: url,
            name: finalName,
            kind: DownloadKind.of(extension: finalExtension, type: type, isFolder: isFolder),
            addedAt: added,
            modifiedAt: values.contentModificationDate ?? added,
            byteSize: byteSize,
            itemCount: isFolder ? visibleItemCount(in: url) : nil,
            isInProgress: isPartial,
            progress: progress,
            site: origin.site,
            savedBy: origin.app
        )
    }

    /// Safari downloads into a bundle holding the partial file and a plist
    /// that says how far along it is.
    private nonisolated static func safariProgress(in bundle: URL) -> (Int?, Double?) {
        guard let data = try? Data(contentsOf: bundle.appendingPathComponent("Info.plist")),
              let info = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any]
        else { return (nil, nil) }
        let soFar = (info["DownloadEntryProgressBytesSoFar"] as? NSNumber)?.intValue
        let total = (info["DownloadEntryProgressTotalToLoad"] as? NSNumber)?.intValue
        guard let soFar, let total, total > 0 else { return (soFar, nil) }
        return (soFar, min(1, Double(soFar) / Double(total)))
    }

    private nonisolated static func visibleItemCount(in folder: URL) -> Int? {
        (try? FileManager.default.contentsOfDirectory(atPath: folder.path))?.filter { !$0.hasPrefix(".") }.count
    }
}

// MARK: - Where it came from

/// What the browser wrote onto the file about where it came from.
struct DownloadOrigin: Sendable {
    var site: String?
    var app: String?

    nonisolated init(reading url: URL) {
        // kMDItemWhereFroms: the file's own address, then the page it was on.
        if let data = Self.extendedAttribute("com.apple.metadata:kMDItemWhereFroms", of: url),
           let froms = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String] {
            let hosts = froms.compactMap { URL(string: $0)?.host(percentEncoded: false) }.filter { !$0.isEmpty }
            // The page names the site better than the server behind the file:
            // drive.google.com, not drive.usercontent.google.com.
            let host = hosts.count > 1 ? hosts[1] : hosts.first
            site = host.map { $0.hasPrefix("www.") ? String($0.dropFirst(4)) : $0 }
        }
        // com.apple.quarantine: "flags;time;app;id".
        if let data = Self.extendedAttribute("com.apple.quarantine", of: url),
           let value = String(data: data, encoding: .utf8) {
            let fields = value.split(separator: ";", omittingEmptySubsequences: false)
            if fields.count > 2, !fields[2].isEmpty { app = String(fields[2]) }
        }
    }

    /// Browsers stamp their name on what they download, not their bundle ID —
    /// and not always the name the app goes by: Chrome writes "Chrome",
    /// AirDrop writes "sharingd". The usual ones, so their icons show.
    static let knownApps: [String: String] = [
        "Chrome": "com.google.Chrome",
        "Google Chrome": "com.google.Chrome",
        "Safari": "com.apple.Safari",
        "Firefox": "org.mozilla.firefox",
        "Arc": "company.thebrowser.Browser",
        "Dia": "company.thebrowser.dia",
        "Microsoft Edge": "com.microsoft.edgemac",
        "Brave Browser": "com.brave.Browser",
        "Opera": "com.operasoftware.Opera",
        "Vivaldi": "com.vivaldi.Vivaldi",
        "sharingd": "com.apple.finder.Open-AirDrop",
        "AirDrop": "com.apple.finder.Open-AirDrop",
        "Mail": "com.apple.mail",
        "Messages": "com.apple.MobileSMS",
        "Slack": "com.tinyspeck.slackmacgap",
        "Discord": "com.hnc.Discord",
        "WhatsApp": "net.whatsapp.WhatsApp",
        "Telegram": "ru.keepcoder.Telegram",
    ]

    private nonisolated static func extendedAttribute(_ name: String, of url: URL) -> Data? {
        url.withUnsafeFileSystemRepresentation { path -> Data? in
            guard let path else { return nil }
            let length = getxattr(path, name, nil, 0, 0, 0)
            guard length > 0 else { return nil }
            var data = Data(count: length)
            let read = data.withUnsafeMutableBytes { getxattr(path, name, $0.baseAddress, length, 0, 0) }
            return read > 0 ? data.prefix(read) : nil
        }
    }
}

// MARK: - Kinds

/// What a download is, for the chips. Decided by file type, with the
/// extensions named outright where the system's types are no help — an
/// After Effects preset is "data" as far as macOS is concerned.
enum DownloadKind: String, CaseIterable, Sendable {
    case image
    case video
    case audio
    case document
    case preset
    case font
    case archive
    case app
    case folder
    case other

    /// Chip label.
    var pluralName: String {
        switch self {
        case .image: "Images"
        case .video: "Videos"
        case .audio: "Audio"
        case .document: "Documents"
        case .preset: "Presets"
        case .font: "Fonts"
        case .archive: "Archives"
        case .app: "Apps"
        case .folder: "Folders"
        case .other: "Other"
        }
    }

    /// Presets, templates, LUTs and project files from the editing apps.
    private static let presetExtensions: Set<String> = [
        "ffx", "mogrt", "prfpset", "epr", "aep", "aet", "prproj", "drp", "drx",
        "cube", "3dl", "look", "lut", "atn", "abr", "grd", "pat", "motn", "moef", "moti",
    ]

    private static let documentExtensions: Set<String> = [
        "pdf", "doc", "docx", "rtf", "txt", "md", "pages", "xls", "xlsx", "csv", "numbers",
        "ppt", "pptx", "key", "epub", "srt", "vtt", "json", "xml", "html", "htm",
    ]

    nonisolated static func of(extension ext: String, type: UTType?, isFolder: Bool) -> DownloadKind {
        if isFolder { return .folder }
        if presetExtensions.contains(ext) { return .preset }
        // Office files are zips underneath; named here so they never count as archives.
        if documentExtensions.contains(ext) { return .document }
        guard let type else { return .other }
        if type.conforms(to: .application) || type.conforms(to: .applicationBundle) { return .app }
        if type.conforms(to: .font) { return .font }
        if type.conforms(to: .image) { return .image }
        // Audio before video: an .m4a is an MPEG-4 file too.
        if type.conforms(to: .audio) { return .audio }
        if type.conforms(to: .movie) || type.conforms(to: .video) { return .video }
        if type.conforms(to: .archive) || type.conforms(to: .diskImage) { return .archive }
        if type.conforms(to: .text) || type.conforms(to: .pdf) || type.conforms(to: .presentation)
            || type.conforms(to: .spreadsheet) { return .document }
        return .other
    }

    /// The extension, lowercased — and for a duplicate saved as
    /// "Glow.ffx 2", the "ffx" before the number. Read by hand: the system
    /// reports no extension at all once there is a space in it.
    nonisolated static func normalizedExtension(of name: String) -> String {
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex else { return "" }
        var ext = name[name.index(after: dot)...].lowercased()
        if let space = ext.firstIndex(of: " "),
           ext[ext.index(after: space)...].allSatisfy(\.isNumber) {
            ext = String(ext[..<space])
        }
        return ext.contains(" ") ? "" : ext
    }
}
