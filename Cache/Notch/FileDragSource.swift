import AppKit
import SwiftUI

/// The part of a download card the mouse talks to: a click opens the file,
/// ⌘-click picks it, a drag carries a copy out — into a Finder folder, an
/// editing app's project, a message — and the round buttons drawn in the
/// card's corners are pressed here too.
///
/// A drag only ever *copies*: dropped anywhere, the file is copied there and
/// the original stays where it was downloaded, so the shelf never loses it.
/// It's AppKit rather than SwiftUI's `onDrag` so it can carry several files
/// at once, with its own picture, and say exactly which operation it allows.
///
/// **Why the buttons are pressed here.** SwiftUI hosts whatever it draws over
/// an AppKit view in a container of its own, and a SwiftUI button in one can
/// lose its press — the card redrawing under the pointer is enough — so ✕
/// looked pressed and did nothing. This view sits on top of the whole card
/// instead and takes every press itself: on a button it runs the button,
/// anywhere else it opens or drags the file. The buttons the card draws are
/// only pictures; `buttons` says where they are.
///
/// The view is transparent. It only listens; the card underneath does all
/// the drawing.
struct FileDragSource: NSViewRepresentable {
    struct Handlers {
        /// The files a drag starting here carries.
        var files: () -> [URL]
        /// What the pointer carries for the first of them.
        var image: () -> NSImage
        var click: () -> Void
        var togglePick: () -> Void
        var hover: (Bool) -> Void
        /// The button under the pointer, or nil — for its hover look.
        var hoverButton: (String?) -> Void
        /// The button held down, or nil once it is let go — for its pressed look.
        var press: (String?) -> Void
        var menu: () -> NSMenu?
        var ended: (NSDragOperation) -> Void
    }

    /// A round button drawn on the card.
    struct CardButton {
        let id: String
        /// Where the card draws it, in the card's points from its top left.
        let frame: CGRect
        let help: String
        let action: () -> Void
    }

    /// False for a download still in progress: half a file is no use anywhere.
    let canDrag: Bool
    /// What the card shows, so only real changes are reported back.
    let isHovered: Bool
    let hoveredButton: String?
    let buttons: [CardButton]
    let handlers: Handlers

    func makeNSView(context: Context) -> FileDragView {
        let view = FileDragView()
        updateNSView(view, context: context)
        return view
    }

    func updateNSView(_ view: FileDragView, context: Context) {
        view.canDrag = canDrag
        view.shownHover = isHovered
        view.shownHoverButton = hoveredButton
        view.handlers = handlers
        view.buttons = buttons
    }
}

final class FileDragView: NSView, NSDraggingSource, NSViewToolTipOwner {
    var canDrag = true
    var handlers: FileDragSource.Handlers?
    /// Whether the card is drawn hovered, and which of its buttons.
    var shownHover = false
    var shownHoverButton: String?
    var buttons: [FileDragSource.CardButton] = [] {
        didSet {
            guard buttons.map(\.frame) != oldValue.map(\.frame) else { return }
            refreshToolTips()
            // The buttons appear under a pointer that may already rest on
            // one — tell the card, once this update is over.
            DispatchQueue.main.async { [weak self] in self?.pointerStill() }
        }
    }

    private var mouseDownEvent: NSEvent?
    private var isDragging = false
    /// The button a press began on, kept from the press itself: it still
    /// counts if the card redraws before the button is let go.
    private var pressed: FileDragSource.CardButton?
    private var shownPress: String?

    /// How far the pointer must travel before a press becomes a drag. Less,
    /// and a click with a tremble in it would start dragging.
    private static let dragThreshold: CGFloat = 4
    /// A button takes a little more than it draws: an easier target.
    private static let buttonSlop: CGFloat = 4

    /// Top-left origin, the way the card lays its buttons out.
    override var isFlipped: Bool { true }

    // MARK: - Mouse

    /// Cache is never the active app, so without this the first click on a
    /// card would only bring its window forward, and do nothing.
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override var mouseDownCanMoveWindow: Bool { false }

    /// A tracking area reports the pointer arriving, moving and leaving.
    /// `.activeAlways` is the load-bearing option, for the same reason as the
    /// notch's hot zone: without it, it only reports while the app is active,
    /// and this one never is.
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(
            rect: bounds,
            options: [.activeAlways, .mouseEnteredAndExited, .mouseMoved, .inVisibleRect],
            owner: self
        ))
    }

    override func mouseEntered(with event: NSEvent) { pointer(at: event.locationInWindow) }
    override func mouseMoved(with event: NSEvent) { pointer(at: event.locationInWindow) }

    override func mouseExited(with event: NSEvent) {
        // Believe the pointer, not the event: AppKit can report leaving while
        // the pointer is still on the card, and a card that drops its hover
        // under a resting pointer blinks, its buttons gone mid-press.
        if let window, bounds.contains(convert(window.mouseLocationOutsideOfEventStream, from: nil)) { return }
        setHover(false, button: nil)
    }

    private func pointer(at locationInWindow: NSPoint) {
        setHover(true, button: button(at: convert(locationInWindow, from: nil))?.id)
    }

    /// The pointer hasn't moved, but what is under it may have.
    private func pointerStill() {
        guard shownHover, let window else { return }
        let location = window.mouseLocationOutsideOfEventStream
        guard bounds.contains(convert(location, from: nil)) else { return }
        pointer(at: location)
    }

    private func setHover(_ hovering: Bool, button: String?) {
        if hovering != shownHover {
            shownHover = hovering
            handlers?.hover(hovering)
        }
        if button != shownHoverButton {
            shownHoverButton = button
            handlers?.hoverButton(button)
        }
    }

    override func mouseDown(with event: NSEvent) {
        mouseDownEvent = event
        isDragging = false
        pressed = button(at: convert(event.locationInWindow, from: nil))
        showPress(pressed?.id)
    }

    override func mouseDragged(with event: NSEvent) {
        if let pressed {
            // Held on a button: it looks pressed while the pointer stays on
            // it, as a button does. A press that began on one never drags.
            showPress(target(of: pressed).contains(convert(event.locationInWindow, from: nil)) ? pressed.id : nil)
            return
        }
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
        defer {
            mouseDownEvent = nil
            pressed = nil
        }
        if let pressed {
            showPress(nil)
            // Let go on the button and it runs; dragged off first, nothing
            // happens — as with any button.
            if target(of: pressed).contains(convert(event.locationInWindow, from: nil)) { pressed.action() }
            return
        }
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

    // MARK: - Buttons

    private func button(at point: CGPoint) -> FileDragSource.CardButton? {
        buttons.first { target(of: $0).contains(point) }
    }

    private func target(of button: FileDragSource.CardButton) -> CGRect {
        button.frame.insetBy(dx: -Self.buttonSlop, dy: -Self.buttonSlop)
    }

    private func showPress(_ id: String?) {
        guard id != shownPress else { return }
        shownPress = id
        handlers?.press(id)
    }

    private func refreshToolTips() {
        removeAllToolTips()
        for button in buttons { addToolTip(button.frame, owner: self, userData: nil) }
    }

    func view(_ view: NSView, stringForToolTip tag: NSView.ToolTipTag, point: NSPoint, userData data: UnsafeMutableRawPointer?) -> String {
        button(at: point)?.help ?? ""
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
