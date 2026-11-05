import AppKit
import Observation

/// Everything the notch UI shows that isn't in the database.
///
/// One instance for the life of the app. The notch's SwiftUI tree is built
/// once and kept, and this is what changes underneath it — which is why
/// opening the panel costs a state change, not a rebuild of every view and a
/// fresh database fetch on each hover, as it used to.
@MainActor
@Observable
final class NotchModel {
    enum Phase: Equatable {
        case closed
        /// The notch widened for a moment to confirm a copy.
        case peek
        case open
    }

    /// The two shelves the open notch can show. They share the search field
    /// and nothing else.
    enum Tab: Equatable {
        case clipboard
        case downloads
    }

    var phase: Phase = .closed
    var metrics: NotchMetrics
    var peek: Peek?

    /// Whichever had the latest news when the notch last opened — a copy or
    /// a download — unless the user picked one since.
    var tab: Tab = .clipboard

    var query = ""
    var filter: ClipFilter = .all
    var starredOnly = false

    /// The card the keyboard is on.
    var selection: UUID?
    /// The card that was just copied, showing its confirmation.
    var copiedClipID: UUID?
    /// Cards deleted in the last few seconds, oldest first. Hidden from the
    /// strip but still in the database, so Undo puts one back exactly where
    /// it was.
    var pendingDeletions: [UUID] = []
    /// ⌘ is held: the first nine cards show their ⌘1–9 shortcut.
    var showsShortcutHints = false
    /// Frozen when the panel opens, so every card's "5 min ago" agrees.
    var now = Date()

    /// Bumped on each open, so the strip goes back to the newest clip.
    var openCount = 0
    /// Bumped to put the cursor in the search field.
    var searchFocusRequests = 0
    var isNamingCollection = false
    /// A card waiting to be filed into the collection being named.
    @ObservationIgnored var clipAwaitingCollection: Clip?

    // MARK: Downloads tab

    var downloadFilter: DownloadFilter = .all
    /// The download the keyboard is on.
    var downloadCursor: String?
    /// Downloads picked with ⌘-click, to drag out or act on together.
    var downloadSelection: Set<String> = []
    /// Downloads that finished while the Downloads tab was not on screen —
    /// the count on its tab.
    var unseenDownloads = 0
    /// Downloads on their way off the shelf — or with their file, to the
    /// Trash. Hidden, but nothing has happened yet until their Undo runs out.
    var pendingRemovals: [String] = []
    /// What the Undo pill says happened.
    var removalLabel = "Removed"
    /// The download that was just copied, showing its confirmation.
    var copiedDownloadID: String?

    /// Keyboard commands from the panel, acted on by the strip, which is the
    /// part that knows which clips are visible and in what order.
    private(set) var command: Command?
    private(set) var commandCount = 0

    enum Command: Equatable {
        case move(Int)
        case copySelection
        case previewSelection
        case deleteSelection
        case copyNumber(Int)
        /// ⌘C on the Downloads tab: the picked files themselves.
        case copyFiles
    }

    func send(_ command: Command) {
        self.command = command
        commandCount += 1
    }

    var silhouette: NotchSilhouette {
        switch phase {
        case .closed: .closed(metrics)
        case .peek: .peek(metrics)
        case .open: .open(metrics)
        }
    }

    init(metrics: NotchMetrics) {
        self.metrics = metrics
    }

    /// Back to a clean slate after the panel closes.
    func resetTransientState() {
        query = ""
        selection = nil
        showsShortcutHints = false
        isNamingCollection = false
        clipAwaitingCollection = nil
        downloadCursor = nil
        downloadSelection.removeAll()
    }
}

/// What the notch shows while confirming a copy or a finished download.
struct Peek: Equatable {
    /// A clip's id, or a download's path.
    let id: String
    /// Short enough for the notch's right ear.
    let label: String
    /// Drawn when there is no picture to show.
    let symbol: String
    let colorText: String?
    let thumbnailKey: String?
    let thumbnailCandidates: [URL]
    /// A download: its picture comes from Quick Look, or it shows its Finder icon.
    let download: DownloadItem?

    @MainActor
    init(_ clip: Clip) {
        id = clip.id.uuidString
        label = clip.isScreenshot ? "Saved" : "Copied"
        symbol = clip.isScreenshot ? "camera.viewfinder" : clip.clipKind.symbolName
        colorText = clip.clipKind == .color ? clip.text : nil
        thumbnailKey = ThumbnailLoader.cardKey(for: clip)
        thumbnailCandidates = ThumbnailLoader.cardCandidates(for: clip)
        download = nil
    }

    /// `count` is how many downloads have finished during this one peek.
    init(_ item: DownloadItem, count: Int) {
        id = item.id
        label = count > 1 ? "\(count) downloaded" : "Downloaded"
        symbol = "arrow.down.circle"
        colorText = nil
        thumbnailKey = nil
        thumbnailCandidates = []
        download = item
    }
}
