import Foundation
import UniformTypeIdentifiers

/// One download on the shelf: a file some app saved, anywhere on this Mac.
struct DownloadItem: Identifiable, Equatable, Sendable {
    /// Stays the same for as long as the shelf remembers the download, even
    /// when the file is moved or renamed.
    let id: String
    /// Where the file is now — the downloading app's temporary file, while
    /// it is still arriving.
    let url: URL
    let name: String
    let kind: DownloadKind
    /// When it landed — or, while it is arriving, when it began.
    let addedAt: Date
    let modifiedAt: Date
    let byteSize: Int?
    /// Still being written by the app downloading it.
    let isInProgress: Bool
    /// 0–1, when the download says how far along it is.
    let progress: Double?
    /// The site, as the browser recorded it — "drive.google.com".
    let site: String?
    /// The app that saved it — "Chrome", "Slack", "AirDrop".
    let savedBy: String?
}

extension DownloadItem {
    /// "24.3 MB", the way the Finder says it.
    var sizeLabel: String? {
        guard let byteSize, byteSize > 0 else { return nil }
        return ByteCountFormatter.string(fromByteCount: Int64(byteSize), countStyle: .file)
    }

    /// The folder it is in — "Downloads", "Launch Film".
    var folderName: String {
        url.deletingLastPathComponent().lastPathComponent
    }

    /// The folder spelled out from home — "~/Desktop/Projects/Launch Film".
    var folderPath: String {
        url.deletingLastPathComponent().path.replacingOccurrences(of: NSHomeDirectory(), with: "~")
    }

    /// Case- and diacritic-insensitive, like the Finder.
    func matches(_ query: String) -> Bool {
        for field in [name, site, savedBy, kind.pluralName, folderName] {
            if let field, field.localizedStandardContains(query) { return true }
        }
        return false
    }
}

// MARK: - Downloads still arriving (any thread)

extension DownloadItem {
    /// The names browsers download under before renaming the finished file:
    /// Chrome and its relatives, Safari's bundle, Firefox, Opera.
    nonisolated static let partialExtensions: Set<String> = ["crdownload", "download", "part", "partial", "opdownload"]

    /// A download still being written: the browser's temporary file, or
    /// Safari's bundle around it. Nil once it is gone.
    nonisolated static func readPartial(at url: URL) -> DownloadItem? {
        let keys: Set<URLResourceKey> = [.isDirectoryKey, .fileSizeKey, .creationDateKey, .contentModificationDateKey]
        guard let values = try? url.resourceValues(forKeys: keys) else { return nil }

        let finalName = url.deletingPathExtension().lastPathComponent
        let ext = DownloadKind.normalizedExtension(of: finalName)
        var byteSize = values.isDirectory == true ? nil : values.fileSize
        var progress: Double?
        if values.isDirectory == true {
            (byteSize, progress) = safariProgress(in: url)
        }
        let marks = DownloadMarks(path: url.path)
        let started = values.creationDate ?? Date()

        return DownloadItem(
            id: "arriving:" + url.path,
            url: url,
            name: finalName,
            kind: DownloadKind.of(extension: ext, type: UTType(filenameExtension: ext)),
            addedAt: started,
            modifiedAt: values.contentModificationDate ?? started,
            byteSize: byteSize,
            isInProgress: true,
            progress: progress,
            site: marks.site,
            savedBy: marks.displayApp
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
}

// MARK: - The marks of a download

/// What macOS and the downloading app write onto a file about where it came
/// from — which is how a download is recognised in any folder, not only in
/// Downloads.
///
/// `com.apple.quarantine` reads "flags;time;app;id". Browsers, AirDrop, Mail
/// and Messages set the download flag; apps that receive files, like Slack
/// and LocalSend, mark them as their own without it. The id is the
/// download's own: a copy, a move, or the files unpacked from a downloaded
/// archive all carry it unchanged.
struct DownloadMarks: Equatable, Sendable {
    var flags: Int?
    /// When the file was marked: the moment it was downloaded.
    var date: Date?
    var app: String?
    var downloadID: String?
    /// The first address in kMDItemWhereFroms: the file itself.
    var source: String?
    /// The page it was on, reduced to the site.
    var site: String?

    /// The flag browsers, AirDrop, Mail and Messages set.
    static let downloadFlag = 0x0001

    /// Apps that receive files and mark them only as their own.
    static let receivingApps: Set<String> = [
        "Slack", "LocalSend", "WhatsApp", "Telegram", "Discord", "Signal", "Messages", "Mail",
        "sharingd", "AirDrop", "Microsoft Teams", "zoom.us",
    ]

    nonisolated init(path: String) {
        if let data = Self.extendedAttribute("com.apple.quarantine", of: path),
           let value = String(data: data, encoding: .utf8) {
            let fields = value.split(separator: ";", omittingEmptySubsequences: false).map(String.init)
            if fields.count > 0 { flags = Int(fields[0], radix: 16) }
            if fields.count > 1, let seconds = Int(fields[1], radix: 16), seconds > 0 {
                date = Date(timeIntervalSince1970: TimeInterval(seconds))
            }
            if fields.count > 2, !fields[2].isEmpty { app = fields[2].replacingOccurrences(of: "\\x20", with: " ") }
            if fields.count > 3, !fields[3].isEmpty { downloadID = fields[3] }
        }
        if let data = Self.extendedAttribute("com.apple.metadata:kMDItemWhereFroms", of: path),
           let froms = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String] {
            source = froms.first
            let hosts = froms.compactMap { URL(string: $0)?.host(percentEncoded: false) }.filter { !$0.isEmpty }
            // The page names the site better than the server behind the file:
            // drive.google.com, not drive.usercontent.google.com.
            let host = hosts.count > 1 ? hosts[1] : hosts.first
            site = host.map { $0.hasPrefix("www.") ? String($0.dropFirst(4)) : $0 }
        }
    }

    /// Downloaded, as far as the marks say.
    var isDownload: Bool {
        if source != nil { return true }
        guard let flags else { return false }
        return flags & Self.downloadFlag != 0 || app.map(Self.receivingApps.contains) == true
    }

    /// The app's name as people know it — AirDrop writes "sharingd".
    var displayApp: String? {
        app == "sharingd" ? "AirDrop" : app
    }

    /// What every copy of this download shares. With an id, that is the id;
    /// without one, the moment, the app, the name and the size together.
    func signature(name: String, size: Int) -> String {
        if let downloadID { return "id:" + downloadID }
        if flags != nil {
            return "mark:\(Int(date?.timeIntervalSince1970 ?? 0))|\(app ?? "")|\(name)|\(size)"
        }
        return "from:\(source ?? "")|\(name)|\(size)"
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
        "Brave": "com.brave.Browser",
        "Comet": "ai.perplexity.comet",
        // Safari's web apps in the Dock.
        "Web App": "com.apple.Safari",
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

    private nonisolated static func extendedAttribute(_ name: String, of path: String) -> Data? {
        path.withCString { cPath -> Data? in
            let length = getxattr(cPath, name, nil, 0, 0, XATTR_NOFOLLOW)
            guard length > 0 else { return nil }
            var data = Data(count: length)
            let read = data.withUnsafeMutableBytes { getxattr(cPath, name, $0.baseAddress, length, 0, XATTR_NOFOLLOW) }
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

    nonisolated static func of(extension ext: String, type: UTType?) -> DownloadKind {
        if presetExtensions.contains(ext) { return .preset }
        // Office files are zips underneath; named here so they never count as archives.
        if documentExtensions.contains(ext) { return .document }
        guard let type else { return .other }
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
