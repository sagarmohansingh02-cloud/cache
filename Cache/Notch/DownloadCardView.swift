import AppKit
import SwiftUI

/// One download on the shelf. Drag it to copy the file anywhere, click to
/// open it, ⌘-click to pick several and drag them out together.
///
/// Built like a clipboard card — the picture fills it, the name and where it
/// came from sit on a dark scrim — so the two shelves read as one app.
struct DownloadCardView: View {
    let item: DownloadItem
    let model: NotchModel
    let actions: DownloadActions
    /// 0–1 while it downloads, when the browser says.
    let progress: Double?
    /// 1–9 for the first nine cards, shown while ⌘ is held.
    let shortcutNumber: Int?

    @State private var isHovered = false
    /// The corner button under the pointer, and the one held down, as
    /// `FileDragSource` reports them.
    @State private var hoveredButton: String?
    @State private var pressedButton: String?
    @State private var picture: CGImage?
    @State private var hasNoPicture = false
    @State private var loadedKey: String?

    private let size = Theme.Notch.card
    private var shape: RoundedRectangle {
        RoundedRectangle(cornerRadius: Theme.Notch.cardRadius, style: .continuous)
    }
    private var pictureKey: String {
        DownloadThumbnails.key(for: item, box: DownloadThumbnails.cardBox)
    }

    init(item: DownloadItem, model: NotchModel, actions: DownloadActions, progress: Double?, shortcutNumber: Int?) {
        self.item = item
        self.model = model
        self.actions = actions
        self.progress = progress
        self.shortcutNumber = shortcutNumber
        // A picture drawn earlier shows on the first frame — scrolling back
        // never flashes an empty card.
        let key = DownloadThumbnails.key(for: item, box: DownloadThumbnails.cardBox)
        if let known = DownloadThumbnails.shared.cached(key) {
            _picture = State(initialValue: known)
            _hasNoPicture = State(initialValue: known == nil)
            _loadedKey = State(initialValue: key)
        }
    }

    var body: some View {
        let isPicked = model.downloadSelection.contains(item.id)
        let isOutlined = isPicked || model.downloadCursor == item.id
        let isCopied = model.copiedDownloadID == item.id
        let scale: CGFloat = isHovered && !isCopied ? 1.02 : 1
        let buttons = cornerButtons(isPicked: isPicked)

        face
            .frame(width: size.width, height: size.height)
            .clipShape(shape)
            .overlay(
                shape.strokeBorder(
                    isOutlined ? Theme.label : (isHovered ? Theme.hairlineHover : Theme.hairline),
                    lineWidth: isOutlined ? 2 : 1
                )
            )
            .overlay {
                if isCopied { CopiedStamp(shape: shape).transition(.opacity) }
            }
            .overlay(alignment: .topLeading) { leadingBadge(isPicked: isPicked) }
            .overlay(alignment: .topLeading) { glyphs(for: buttons) }
            .scaleEffect(scale)
            .animation(Theme.hover, value: isHovered)
            // On top of everything, and not scaled with the card: every press,
            // drag and hover on it lands on this one view, the buttons' too.
            .overlay {
                FileDragSource(
                    canDrag: !item.isInProgress,
                    isHovered: isHovered,
                    hoveredButton: hoveredButton,
                    buttons: buttons.map { button in
                        FileDragSource.CardButton(
                            id: button.id,
                            frame: Self.scaled(button.frame, by: scale, in: size),
                            help: button.help,
                            action: button.action
                        )
                    },
                    handlers: handlers
                )
            }
            .task(id: pictureKey) { await loadPicture() }
            // The pointer can leave while the panel is hidden, unseen.
            .onChange(of: model.openCount) { _, _ in
                isHovered = false
                hoveredButton = nil
                pressedButton = nil
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(accessibilityText)
            .accessibilityHint(item.isInProgress ? "Still downloading" : "Opens the file")
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { actions.open(item) }
            .accessibilityAction(named: "Show in Finder") { actions.reveal([item]) }
            .accessibilityAction(named: "Copy") { actions.copy([item]) }
            .accessibilityAction(named: "Delete from Notch") { actions.remove([item]) }
            .accessibilityAction(named: "Move File to Trash") { actions.trash([item]) }
    }

    // MARK: - Faces

    @ViewBuilder
    private var face: some View {
        if item.isInProgress {
            progressFace
        } else if picture != nil || (expectsPicture && !hasNoPicture) {
            pictureFace
        } else {
            iconFace
        }
    }

    /// Kinds Quick Look can usually draw. Anything else goes straight to its
    /// icon rather than showing an empty picture first.
    private var expectsPicture: Bool {
        [.image, .video, .document, .font].contains(item.kind)
    }

    private var pictureFace: some View {
        let letterboxed = picture.map(Self.needsLetterbox) ?? false

        return ZStack(alignment: .bottomLeading) {
            Theme.cardSurface

            if let picture {
                if letterboxed {
                    // A panorama or a thin strip, cropped to fill, would be a
                    // meaningless close-up. Show the whole of it instead.
                    Image(decorative: picture, scale: 1)
                        .resizable()
                        .interpolation(.high)
                        .aspectRatio(contentMode: .fit)
                        .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                        .padding(.horizontal, 12)
                        .padding(.top, 12)
                        .padding(.bottom, 56)
                        .frame(width: size.width, height: size.height)
                        .transition(.opacity)
                } else {
                    // A document shows its top — the title, not the middle of a page.
                    Image(decorative: picture, scale: 1)
                        .resizable()
                        .interpolation(.high)
                        .aspectRatio(contentMode: .fill)
                        .frame(width: size.width, height: size.height, alignment: item.kind == .document ? .top : .center)
                        .clipped()
                        .transition(.opacity)
                }
            } else {
                Image(nsImage: FileIcons.icon(for: item))
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 56, height: 56)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .padding(.bottom, 44)
            }

            // Keeps white text legible over any picture, including a white one.
            LinearGradient(
                colors: [.black.opacity(0), .black.opacity(0.32), .black.opacity(0.8)],
                startPoint: UnitPoint(x: 0.5, y: 0.38),
                endPoint: .bottom
            )

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 5) {
                    if item.kind == .video {
                        Image(systemName: "play.fill").font(.system(size: 9, weight: .bold))
                    }
                    Text(item.name)
                        .font(.system(size: 13, weight: .semibold))
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
                .foregroundStyle(Theme.label)
                .padding(.horizontal, 12)

                FolderLine(name: item.folderName, tint: Theme.label.opacity(0.62))
                    .padding(.horizontal, 12)
                footer.padding(.top, 3)
            }
        }
    }

    private var iconFace: some View {
        VStack(alignment: .leading, spacing: 0) {
            Image(nsImage: FileIcons.icon(for: item))
                .resizable()
                .interpolation(.high)
                .frame(width: 48, height: 48)
                .padding(.leading, 10)
                .padding(.top, 10)
            Spacer(minLength: 4)
            Text(item.name)
                .font(Theme.cardText.weight(.semibold))
                .foregroundStyle(Theme.label)
                .lineLimit(2)
                .truncationMode(.middle)
                .padding(.horizontal, 13)
            FolderLine(name: item.folderName, tint: Theme.secondaryLabel)
                .padding(.horizontal, 13)
                .padding(.top, 1)
            footer.padding(.top, 5)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .background(surface(scrim: 0.78))
    }

    /// Still arriving: dimmed, not draggable, with how far along it is.
    private var progressFace: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .top) {
                Image(nsImage: FileIcons.icon(for: item))
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 48, height: 48)
                    .opacity(0.5)
                Spacer(minLength: 0)
                if let progress {
                    Text(progress.formatted(.percent.precision(.fractionLength(0))))
                        .font(Theme.meta.monospacedDigit())
                        .foregroundStyle(Theme.secondaryLabel)
                        .contentTransition(.numericText())
                } else {
                    ProgressView().controlSize(.small)
                }
            }
            .padding(.leading, 10)
            .padding(.top, 10)
            .padding(.trailing, 12)

            Spacer(minLength: 4)
            Text(item.name)
                .font(Theme.cardText.weight(.semibold))
                .foregroundStyle(Theme.label.opacity(0.7))
                .lineLimit(2)
                .truncationMode(.middle)
                .padding(.horizontal, 13)
            Text(statusLine)
                .font(.system(size: 11.5, weight: .medium))
                .foregroundStyle(Theme.secondaryLabel)
                .lineLimit(1)
                .padding(.horizontal, 13)
                .padding(.top, 1)
            ProgressTrack(progress: progress)
                .padding(.horizontal, 13)
                .padding(.top, 9)
                .padding(.bottom, 13)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .background(surface(scrim: 0.78))
    }

    // MARK: - Pieces

    /// App icon · how long ago · size — the same footer as a clipboard card.
    private var footer: some View {
        HStack(spacing: 6) {
            if let icon = FileIcons.appIcon(named: item.savedBy) {
                Image(nsImage: icon)
                    .resizable()
                    .interpolation(.high)
                    .frame(width: Theme.Notch.footerIcon, height: Theme.Notch.footerIcon)
            }
            Text(RelativeTime.string(for: item.addedAt, now: model.now))
                .lineLimit(1)
            Spacer(minLength: 4)
            if let size = item.sizeLabel {
                Text(size).lineLimit(1)
            }
        }
        .font(Theme.meta)
        .foregroundStyle(Theme.label.opacity(0.8))
        .padding(.horizontal, 12)
        .padding(.bottom, 11)
    }

    private var statusLine: String {
        var parts = ["Downloading"]
        if let size = item.sizeLabel { parts.append(size) }
        parts.append("into \(item.folderName)")
        return parts.joined(separator: " · ")
    }

    /// Every card darkens toward the bottom, so the footer always sits on the
    /// same ground whatever the face above it.
    private func surface(scrim strength: Double) -> some View {
        ZStack {
            Theme.cardSurface
            LinearGradient(
                stops: [
                    .init(color: .black.opacity(0), location: 0.5),
                    .init(color: .black.opacity(strength), location: 1),
                ],
                startPoint: .top,
                endPoint: .bottom
            )
        }
    }

    // MARK: - Corner buttons

    /// A round button in a corner of the card: drawn here, pressed through
    /// `FileDragSource`, which needs to know where it is.
    private struct CardButton: Identifiable {
        let id: String
        let symbol: String
        let help: String
        /// Turns red under the pointer, so it announces itself before the click.
        var isDestructive = false
        /// In the card's points, from its top left, before the hover scale.
        let frame: CGRect
        let action: () -> Void
    }

    private static let buttonSide: CGFloat = 24
    private static let buttonInset: CGFloat = 8
    private static let buttonGap: CGFloat = 6

    /// Under the pointer: Delete top left, as on a clipboard card — off the
    /// shelf, with Undo, the file itself untouched — unless the corner is
    /// showing a badge; Show in Finder top right, with Quick Look beside it
    /// once the file has finished arriving.
    private func cornerButtons(isPicked: Bool) -> [CardButton] {
        guard isHovered else { return [] }
        let side = Self.buttonSide, inset = Self.buttonInset
        func trailing(_ slot: Int) -> CGRect {
            CGRect(x: size.width - inset - side - CGFloat(slot) * (side + Self.buttonGap), y: inset, width: side, height: side)
        }

        var buttons: [CardButton] = []
        if !model.showsShortcutHints, !isPicked, !item.isInProgress {
            buttons.append(CardButton(
                id: "delete", symbol: "trash", help: "Delete from the notch — the file stays where it is",
                isDestructive: true, frame: CGRect(x: inset, y: inset, width: side, height: side)
            ) { actions.remove([item]) })
        }
        buttons.append(CardButton(id: "reveal", symbol: "folder", help: "Show in Finder", frame: trailing(0)) {
            actions.reveal(actions.picked(with: item))
        })
        if !item.isInProgress {
            buttons.append(CardButton(id: "preview", symbol: "eye", help: "Quick Look", frame: trailing(1)) {
                actions.preview(item)
            })
        }
        return buttons
    }

    /// The buttons' pictures, each placed where `cornerButtons` says it is.
    private func glyphs(for buttons: [CardButton]) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach(buttons) { button in
                CornerGlyph(
                    symbol: button.symbol,
                    warns: button.isDestructive && hoveredButton == button.id,
                    isPressed: pressedButton == button.id
                )
                    .position(x: button.frame.midX, y: button.frame.midY)
                    .transition(.opacity)
            }
        }
        .frame(width: size.width, height: size.height, alignment: .topLeading)
        .allowsHitTesting(false)
    }

    /// Where a button is drawn once the card has grown under the pointer.
    private static func scaled(_ frame: CGRect, by scale: CGFloat, in card: CGSize) -> CGRect {
        let center = CGPoint(x: card.width / 2, y: card.height / 2)
        return CGRect(
            x: center.x + (frame.minX - center.x) * scale,
            y: center.y + (frame.minY - center.y) * scale,
            width: frame.width * scale,
            height: frame.height * scale
        )
    }

    /// Top left, in place of Remove: the ⌘1–9 badge while ⌘ is held, a tick
    /// on a picked card.
    @ViewBuilder
    private func leadingBadge(isPicked: Bool) -> some View {
        if model.showsShortcutHints, let shortcutNumber {
            ShortcutBadge(number: shortcutNumber).padding(Self.buttonInset).transition(.opacity)
        } else if isPicked {
            PickedBadge().padding(Self.buttonInset).transition(.scale(scale: 0.6).combined(with: .opacity))
        }
    }

    private var handlers: FileDragSource.Handlers {
        FileDragSource.Handlers(
            files: { actions.dragFiles(for: item) },
            image: { dragImage },
            click: { actions.open(item) },
            togglePick: { actions.togglePick(item) },
            hover: { hovering in
                isHovered = hovering
                if !hovering {
                    hoveredButton = nil
                    pressedButton = nil
                }
            },
            hoverButton: { id in hoveredButton = id },
            press: { id in pressedButton = id },
            menu: { actions.menu(for: item) },
            ended: { operation in actions.dragEnded(operation) }
        )
    }

    /// What the pointer carries: the picture, small, the way the Finder
    /// carries a file — or else the file's icon.
    private var dragImage: NSImage {
        if let picture {
            // Drawn at 2× for the card; the drag shows it at most 128 points long.
            let longest = CGFloat(max(picture.width, picture.height)) / 2
            let scale = min(1, 128 / max(longest, 1))
            let size = NSSize(width: CGFloat(picture.width) / 2 * scale, height: CGFloat(picture.height) / 2 * scale)
            return NSImage(cgImage: picture, size: size)
        }
        let icon = (FileIcons.icon(for: item).copy() as? NSImage) ?? NSImage()
        icon.size = NSSize(width: 64, height: 64)
        return icon
    }

    /// Much wider or taller than the card: filling would crop it to a sliver.
    private static func needsLetterbox(_ image: CGImage) -> Bool {
        let aspect = CGFloat(image.width) / CGFloat(max(image.height, 1))
        let card = Theme.Notch.card.width / Theme.Notch.card.height
        return aspect > card * 1.75 || aspect < card / 2.2
    }

    private func loadPicture() async {
        guard !item.isInProgress, expectsPicture, loadedKey != pictureKey else { return }
        let key = pictureKey
        let image = await DownloadThumbnails.shared.thumbnail(for: item.url, key: key, box: DownloadThumbnails.cardBox)
        withAnimation(.easeOut(duration: 0.2)) {
            picture = image
            hasNoPicture = image == nil
            loadedKey = key
        }
    }

    private var accessibilityText: String {
        var parts = ["Download", item.name]
        if item.isInProgress { parts.append("still downloading") }
        if let site = item.site { parts.append("from \(site)") }
        if let size = item.sizeLabel { parts.append(size) }
        parts.append(RelativeTime.string(for: item.addedAt, now: model.now))
        if model.downloadSelection.contains(item.id) { parts.append("picked") }
        return parts.joined(separator: ", ")
    }
}

// MARK: - Small parts

/// Where the file is — downloads can be saved into any folder, so the card
/// says which.
private struct FolderLine: View {
    let name: String
    let tint: Color

    var body: some View {
        HStack(spacing: 4) {
            Image(systemName: "folder")
                .font(.system(size: 10, weight: .semibold))
            Text(name)
                .font(.system(size: 11.5, weight: .medium))
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .foregroundStyle(tint)
    }
}

/// `CornerButton`'s look without its button: on a download card the pointer
/// belongs to `FileDragSource`, which says when one is hovered or held.
private struct CornerGlyph: View {
    let symbol: String
    /// A delete button under the pointer: red, as on a clipboard card.
    let warns: Bool
    let isPressed: Bool

    var body: some View {
        Image(systemName: symbol)
            .font(.system(size: 10.5, weight: .bold))
            .foregroundStyle(.white)
            .frame(width: 24, height: 24)
            .background(Circle().fill(warns ? Theme.destructive : .black.opacity(0.6)))
            .overlay(Circle().strokeBorder(.white.opacity(warns ? 0 : 0.14)))
            .animation(Theme.hover, value: warns)
            .scaleEffect(isPressed ? 0.9 : 1)
            .animation(.spring(response: 0.2, dampingFraction: 0.7), value: isPressed)
            .accessibilityHidden(true)
    }
}

private struct PickedBadge: View {
    var body: some View {
        Image(systemName: "checkmark")
            .font(.system(size: 10.5, weight: .bold))
            .foregroundStyle(Theme.ink)
            .frame(width: 24, height: 24)
            .background(Circle().fill(Theme.label))
            .accessibilityHidden(true)
    }
}

/// A thin bar that fills as the download arrives — just the track, while the
/// browser hasn't said how big the file is.
private struct ProgressTrack: View {
    let progress: Double?

    var body: some View {
        GeometryReader { proxy in
            ZStack(alignment: .leading) {
                Capsule().fill(Theme.label.opacity(0.14))
                if let progress {
                    Capsule()
                        .fill(Theme.label)
                        .frame(width: max(4, proxy.size.width * progress))
                }
            }
        }
        .frame(height: 4)
        .animation(.easeOut(duration: 0.25), value: progress)
    }
}
