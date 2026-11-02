import AppKit
import QuickLookThumbnailing
import UniformTypeIdentifiers

/// Pictures of downloads — a frame of a video, the top of a PDF, a font's
/// letters, the picture itself — drawn by Quick Look off the main thread,
/// and kept.
///
/// Quick Look is what the Finder uses for its own icons and previews, so a
/// card shows exactly what the Finder would.
final class DownloadThumbnails: @unchecked Sendable {
    static let shared = DownloadThumbnails()

    /// A picture, or a remembered "Quick Look has none" — so a zip isn't
    /// asked about again every time its card scrolls into view.
    private final class Entry {
        let image: CGImage?
        init(_ image: CGImage?) { self.image = image }
    }

    /// `NSCache` drops entries on its own under memory pressure, which is the
    /// right behaviour for something resident all day.
    private let cache: NSCache<NSString, Entry> = {
        let cache = NSCache<NSString, Entry>()
        cache.totalCostLimit = 64 * 1_024 * 1_024
        return cache
    }()

    /// Quick Look fits a thumbnail inside the box it's given, never crops.
    /// This box is big enough that the picture still fills a card crisply
    /// when cropped to it, landscape or portrait.
    static let cardBox = CGSize(width: 280, height: 370)

    private init() {}

    static func key(for item: DownloadItem, box: CGSize) -> String {
        "\(item.url.path)|\(item.modifiedAt.timeIntervalSinceReferenceDate)|\(Int(box.width))x\(Int(box.height))"
    }

    /// nil: never asked. `.some(nil)`: asked, and there is no picture.
    func cached(_ key: String) -> CGImage?? {
        cache.object(forKey: key as NSString).map(\.image)
    }

    func thumbnail(for url: URL, key: String, box: CGSize, scale: CGFloat = 2) async -> CGImage? {
        if let known = cached(key) { return known }
        let request = QLThumbnailGenerator.Request(fileAt: url, size: box, scale: scale, representationTypes: .thumbnail)
        let image = try? await QLThumbnailGenerator.shared.generateBestRepresentation(for: request).cgImage
        cache.setObject(Entry(image), forKey: key as NSString, cost: image.map { $0.bytesPerRow * $0.height } ?? 64)
        return image
    }
}

/// Finder icons for downloads, and for the apps that saved them — looked up
/// once and kept.
@MainActor
enum FileIcons {
    private static var icons: [String: NSImage] = [:]
    private static var appIcons: [String: NSImage?] = [:]

    static func icon(for item: DownloadItem) -> NSImage {
        // A file still downloading has no icon of its own yet; its type does.
        let key = item.isInProgress ? "type:" + (item.name as NSString).pathExtension.lowercased() : item.url.path
        if let icon = icons[key] { return icon }

        let icon: NSImage
        if item.isInProgress {
            let type = UTType(filenameExtension: (item.name as NSString).pathExtension) ?? .data
            icon = NSWorkspace.shared.icon(for: type)
        } else {
            icon = NSWorkspace.shared.icon(forFile: item.url.path)
        }
        if icons.count > 300 { icons.removeAll() }
        icons[key] = icon
        return icon
    }

    /// The icon of the app that saved a download — Chrome, Safari, AirDrop.
    static func appIcon(named name: String?) -> NSImage? {
        guard let name else { return nil }
        if let known = appIcons[name] { return known }

        var icon: NSImage?
        if let bundleID = DownloadOrigin.knownApps[name] {
            icon = AppIconCache.icon(forBundleID: bundleID)
        }
        if icon == nil {
            let path = "/Applications/\(name).app"
            if FileManager.default.fileExists(atPath: path) { icon = NSWorkspace.shared.icon(forFile: path) }
        }
        appIcons[name] = icon
        return icon
    }
}
