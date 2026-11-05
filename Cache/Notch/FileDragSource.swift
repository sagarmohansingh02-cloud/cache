import AppKit
import SwiftUI

/// The part of a download card the mouse talks to: a click opens the file,
/// ⌘-click picks it, a drag carries a copy out — into a Finder folder, an
/// editing app's project, a message.
///
/// A drag only ever *copies*: dropped anywhere, the file is copied there and
/// the original stays where it was downloaded, so the shelf never loses it.
/// It's AppKit rather than SwiftUI's `onDrag` so it can carry several files
/// at once, with its own picture, and say exactly which operation it allows.
///
/// The view is transparent and sits over the card. It only listens; the card
/// underneath does all the drawing.
struct FileDragSource: NSViewRepresentable {
    struct Handlers {
        /// The files a drag starting here carries.
        var files: () -> [URL]
        /// What the pointer carries for the first of them.
        var image: () -> NSImage
        var click: () -> Void
        var togglePick: () -> Void
        var hover: (Bool) -> Void
        var menu: () -> NSMenu?
        var ended: (NSDragOperation) -> Void
    }

    /// False for a download still in progress: half a file is no use anywhere.
    let canDrag: Bool
    let handlers: Handlers

    func makeNSView(context: Context) -> FileDragView {
        let view = FileDragView()
        view.canDrag = canDrag
        view.handlers = handlers
        return view
    }

    func updateNSView(_ view: FileDragView, context: Context) {
        view.canDrag = canDrag
        view.handlers = handlers
    }
}

final class FileDragView: NSView, NSDraggingSource {
    var canDrag = true
    var handlers: FileDragSource.Handlers?

    private var mouseDownEvent: NSEvent?
    private var isDragging = false

    /// How far the pointer must travel before a press becomes a drag. Less,
    /// and a click with a tremble in it would start dragging.
    private static let dragThreshold: CGFloat = 4

    // MARK: - Mouse

    /// Cache is never the active app, so without this the first click on a
    /// card would only bring its window forward, and do nothing.
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override var mouseDownCanMoveWindow: Bool { false }

    /// A tracking area reports the pointer arriving and leaving. `.activeAlways`
    /// is the load-bearing option, for the same reason as the notch's hot zone:
    /// without it, it only reports while the app is active, and this one never is.
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(
            rect: bounds,
            options: [.activeAlways, .mouseEnteredAndExited, .inVisibleRect],
            owner: self
        ))
    }

    override func mouseEntered(with event: NSEvent) { handlers?.hover(true) }
    override func mouseExited(with event: NSEvent) { handlers?.hover(false) }

    override func mouseDown(with event: NSEvent) {
        mouseDownEvent = event
        isDragging = false
    }

    override func mouseDragged(with event: NSEvent) {
        guard canDrag, !isDragging, let start = mouseDownEvent, let handlers else { return }
        let dx = event.locationInWindow.x - start.locationInWindow.x
        let dy = event.locationInWindow.y - start.locationInWindow.y
        guard dx * dx + dy * dy >= Self.dragThreshold * Self.dragThreshold else { return }

        let files = handlers.files()
        guard !files.isEmpty else { return }
        isDragging = true

        // Each file goes on the drag as a file URL — the form the Finder,
        // browsers' upload fields, editing apps and chat apps all read.
        let origin = convert(start.locationInWindow, from: nil)
        let items = files.enumerated().map { index, url -> NSDraggingItem in
            let item = NSDraggingItem(pasteboardWriter: url as NSURL)
            let image = index == 0 ? handlers.image() : Self.icon(for: url)
            let frame = CGRect(
                x: origin.x - image.size.width / 2,
                y: origin.y - image.size.height / 2,
                width: image.size.width,
                height: image.size.height
            )
            item.setDraggingFrame(frame, contents: image)
            return item
        }

        let session = beginDraggingSession(with: items, event: start, source: self)
        session.animatesToStartingPositionsOnCancelOrFail = true
        // Several files gather under the pointer, with a count, as in the Finder.
        session.draggingFormation = files.count > 1 ? .pile : .default
    }

    override func mouseUp(with event: NSEvent) {
        defer { mouseDownEvent = nil }
        guard !isDragging, mouseDownEvent != nil else { return }
        if event.modifierFlags.intersection([.command, .shift]).isEmpty {
            handlers?.click()
        } else {
            handlers?.togglePick()
        }
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        handlers?.menu()
    }

    // MARK: - NSDraggingSource

    func draggingSession(_ session: NSDraggingSession, sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        // Copy only: the Finder then copies even within one disk, where it
        // would otherwise move. Dropped back on Cache's own panel, a file has
        // nowhere to go.
        context == .outsideApplication ? .copy : []
    }

    /// The Finder or the receiving app makes the copy itself; nothing is left
    /// for Cache to do but notice.
    func draggingSession(_ session: NSDraggingSession, endedAt screenPoint: NSPoint, operation: NSDragOperation) {
        isDragging = false
        mouseDownEvent = nil
        handlers?.ended(operation)
    }

    private static func icon(for url: URL) -> NSImage {
        let icon = NSWorkspace.shared.icon(forFile: url.path)
        icon.size = NSSize(width: 64, height: 64)
        return icon
    }
}

/// A menu item that runs a closure. AppKit menus speak target–action; the
/// views here speak closures.
final class ActionMenuItem: NSMenuItem {
    private let handler: () -> Void

    init(_ title: String, handler: @escaping () -> Void) {
        self.handler = handler
        super.init(title: title, action: #selector(run), keyEquivalent: "")
        target = self
    }

    required init(coder: NSCoder) {
        fatalError("init(coder:) is not used — menu items are created in code")
    }

    @objc private func run() { handler() }
}
