import AppKit
import AVKit
import PDFKit
import SwiftUI

/// A closer look at a download, hanging below the notch — enough to be sure
/// it's the right file before dragging it anywhere.
///
/// Drawn in Cache's own window rather than handed to Quick Look's preview
/// view, which renders in another process and can come up blank in a panel
/// like this one: a video gets a player, a PDF its pages, anything else the
/// large picture Quick Look draws of it.
struct DownloadPreviewView: View {
    let item: DownloadItem
    let actions: DownloadActions
    let onClose: () -> Void

    @State private var hasAppeared = false

    static let size = CGSize(width: 760, height: 480)

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 24, style: .continuous)

        VStack(spacing: 0) {
            header
            Rectangle().fill(Theme.hairline).frame(height: 1)
            content
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                .padding(14)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .background(shape.fill(Theme.ink))
        .clipShape(shape)
        .overlay(shape.strokeBorder(Theme.hairline))
        .scaleEffect(hasAppeared || Theme.reduceMotion ? 1 : 0.97, anchor: .top)
        .opacity(hasAppeared ? 1 : 0)
        .onAppear { withAnimation(Theme.open) { hasAppeared = true } }
        .environment(\.colorScheme, .dark)
    }

    @ViewBuilder
    private var content: some View {
        switch item.kind {
        case .video, .audio:
            MediaPlayer(url: item.url)
        case .document where item.url.pathExtension.lowercased() == "pdf":
            PDFPages(url: item.url)
        default:
            PicturePreview(item: item)
        }
    }

    private var header: some View {
        HStack(spacing: 12) {
            Image(nsImage: FileIcons.icon(for: item))
                .resizable()
                .interpolation(.high)
                .frame(width: 30, height: 30)

            VStack(alignment: .leading, spacing: 2) {
                Text(item.name)
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(Theme.label)
                    .lineLimit(1)
                    .truncationMode(.middle)
                // Trimmed from the middle, so the folder at the end stays readable.
                Text(metadata)
                    .font(.system(size: 11.5))
                    .foregroundStyle(Theme.secondaryLabel)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .help(item.url.path)
            }

            Spacer(minLength: 12)

            // Kept apart from the others, so no click meant for them lands on it.
            DeleteButton(help: "Move File to Trash") { actions.trash([item]) }
                .padding(.trailing, 6)

            PillButton(title: "Show in Finder", isPrimary: false) { actions.reveal([item]) }
            PillButton(title: "Copy", isPrimary: false) { actions.copy([item]) }
            PillButton(title: "Open", isPrimary: true) { actions.open(item) }

            Button(action: onClose) {
                Image(systemName: "xmark")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundStyle(Theme.secondaryLabel)
                    .frame(width: 28, height: 28)
                    .background(Circle().fill(Theme.raised))
                    .contentShape(Circle())
            }
            .buttonStyle(PressableStyle())
            .help("Close (Esc)")
        }
        .padding(.horizontal, 18)
        .frame(height: 62)
    }

    /// `24.3 MB · drive.google.com · Chrome · 5 min ago · in ~/Desktop/Launch`
    private var metadata: String {
        var parts: [String] = []
        if let size = item.sizeLabel { parts.append(size) }
        if let site = item.site { parts.append(site) }
        if let app = item.savedBy { parts.append(app) }
        parts.append(RelativeTime.string(for: item.addedAt))
        parts.append("in \(item.folderPath)")
        return parts.joined(separator: " · ")
    }
}

// MARK: - Bodies

/// The picture Quick Look draws of a file — the image itself, a font's
/// letters, a document's first page — fitted whole.
private struct PicturePreview: View {
    let item: DownloadItem

    @State private var picture: CGImage?
    @State private var isLoading = true

    /// The preview's body, in points; Quick Look draws at twice this.
    private static let box = CGSize(width: 732, height: 389)

    var body: some View {
        ZStack {
            if let picture {
                Image(decorative: picture, scale: 2)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fit)
                    .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                    .transition(.opacity)
            } else if isLoading {
                ProgressView().controlSize(.small)
            } else {
                VStack(spacing: 14) {
                    Image(nsImage: FileIcons.icon(for: item))
                        .resizable()
                        .interpolation(.high)
                        .frame(width: 96, height: 96)
                    Text("No preview for this kind of file.")
                        .font(.system(size: 12.5, weight: .medium))
                        .foregroundStyle(Theme.secondaryLabel)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task(id: item.id) {
            let key = DownloadThumbnails.key(for: item, box: Self.box)
            let image = await DownloadThumbnails.shared.thumbnail(for: item.url, key: key, box: Self.box)
            withAnimation(.easeOut(duration: 0.2)) {
                picture = image
                isLoading = false
            }
        }
    }
}

/// AVKit's player, paused on the first frame. Nothing starts making sound
/// just because it was looked at.
private struct MediaPlayer: NSViewRepresentable {
    let url: URL

    func makeNSView(context: Context) -> AVPlayerView {
        let view = AVPlayerView()
        view.controlsStyle = .inline
        view.showsFullScreenToggleButton = false
        view.videoGravity = .resizeAspect
        view.appearance = NSAppearance(named: .darkAqua)
        view.player = AVPlayer(url: url)
        return view
    }

    func updateNSView(_ view: AVPlayerView, context: Context) {}

    /// The preview closing stops playback and lets go of the file.
    static func dismantleNSView(_ view: AVPlayerView, coordinator: ()) {
        view.player?.pause()
        view.player = nil
    }
}

/// PDFKit's page view, fitted to the width, scrolling through the pages.
private struct PDFPages: NSViewRepresentable {
    let url: URL

    func makeNSView(context: Context) -> PDFView {
        let view = PDFView()
        view.document = PDFDocument(url: url)
        view.autoScales = true
        view.displayMode = .singlePageContinuous
        view.backgroundColor = .black
        view.appearance = NSAppearance(named: .darkAqua)
        return view
    }

    func updateNSView(_ view: PDFView, context: Context) {}
}
