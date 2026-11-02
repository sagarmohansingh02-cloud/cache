import Foundation

/// What the Downloads tab's chip row is showing.
enum DownloadFilter: Hashable {
    case all
    case kind(DownloadKind)
}

/// One pass over the shelf that yields both the visible downloads and every
/// chip's count — the same shape as `ClipIndex`, for the same reason.
struct DownloadIndex {
    private(set) var visible: [DownloadItem] = []
    private(set) var total = 0
    private(set) var kinds: [DownloadKind: Int] = [:]

    /// `hidden` holds downloads waiting out their Undo on the way to the Trash.
    init(items: [DownloadItem], filter: DownloadFilter, query: String, hidden: Set<String>) {
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines)
        visible.reserveCapacity(items.count)

        for item in items where !hidden.contains(item.id) {
            total += 1
            kinds[item.kind, default: 0] += 1

            if case .kind(let wanted) = filter, item.kind != wanted { continue }
            if !needle.isEmpty && !item.matches(needle) { continue }
            visible.append(item)
        }
    }

    func count(for filter: DownloadFilter) -> Int {
        switch filter {
        case .all: total
        case .kind(let kind): kinds[kind] ?? 0
        }
    }
}
