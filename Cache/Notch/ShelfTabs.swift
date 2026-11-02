import SwiftUI

/// Clipboard or Downloads — the switch at the top left of the open notch.
///
/// One white pill slides between the two, the way the active chip slides
/// below it. The tab you are on spells out its name; the other is an icon,
/// with a count when downloads have arrived that you haven't seen.
struct ShelfTabs: View {
    @Bindable var model: NotchModel
    let select: (NotchModel.Tab) -> Void

    @Namespace private var pill
    @State private var hovered: NotchModel.Tab?

    var body: some View {
        HStack(spacing: 2) {
            segment(.clipboard, symbol: "doc.on.clipboard", title: "Clipboard", badge: 0)
            segment(.downloads, symbol: "arrow.down.circle", title: "Downloads", badge: model.unseenDownloads)
        }
        .padding(3)
        .background(Capsule().fill(Theme.raised))
    }

    private func segment(_ tab: NotchModel.Tab, symbol: String, title: String, badge: Int) -> some View {
        let isActive = model.tab == tab

        return Button {
            select(tab)
        } label: {
            HStack(spacing: 6) {
                Image(systemName: symbol)
                    .font(.system(size: 13, weight: .semibold))
                if isActive {
                    Text(title)
                        .font(.system(size: 13, weight: .semibold))
                        .fixedSize()
                        .transition(.opacity)
                }
            }
            .foregroundStyle(isActive ? Theme.ink : Theme.label.opacity(0.92))
            .padding(.horizontal, isActive ? 12 : 0)
            .frame(minWidth: 28, minHeight: 28)
            .background {
                if isActive {
                    Capsule().fill(Theme.label).matchedGeometryEffect(id: "tab", in: pill)
                } else if hovered == tab {
                    Capsule().fill(Theme.raisedHover)
                }
            }
            .overlay(alignment: .topTrailing) {
                if badge > 0 && !isActive {
                    CountBadge(count: badge)
                        .offset(x: 6, y: -6)
                        .transition(.scale(scale: 0.5).combined(with: .opacity))
                }
            }
            .contentShape(Capsule())
        }
        .buttonStyle(PressableStyle(scale: 0.96))
        .onHover { hovering in
            withAnimation(Theme.hover) { hovered = hovering ? tab : (hovered == tab ? nil : hovered) }
        }
        .help(isActive ? title : "Show \(title) (⇥)")
        .accessibilityLabel(badge > 0 ? "\(title), \(badge) new" : title)
        .accessibilityAddTraits(isActive ? .isSelected : [])
    }
}

/// How many downloads are waiting to be seen.
private struct CountBadge: View {
    let count: Int

    var body: some View {
        Text(count > 99 ? "99+" : "\(count)")
            .font(.system(size: 10, weight: .bold).monospacedDigit())
            .foregroundStyle(Theme.ink)
            .padding(.horizontal, 4)
            .frame(minWidth: 16, minHeight: 16)
            .background(Capsule().fill(Theme.label))
            .overlay(Capsule().strokeBorder(Theme.ink, lineWidth: 1.5))
            .contentTransition(.numericText())
    }
}
