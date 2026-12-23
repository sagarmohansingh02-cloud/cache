namespace Cache.Core;

/// <summary>What the chip row is showing.</summary>
public abstract record ClipFilter
{
    public sealed record All : ClipFilter;
    public sealed record Screenshots : ClipFilter;
    public sealed record OfKind(ClipKind Kind) : ClipFilter;
    public sealed record InCollection(string Name) : ClipFilter;

    public static readonly ClipFilter Everything = new All();
}

/// <summary>One pass over the history that yields both the visible clips and every chip's count.</summary>
public sealed class ClipIndex
{
    private readonly Dictionary<ClipKind, int> _kinds = [];
    private readonly Dictionary<string, int> _collections = new(StringComparer.Ordinal);

    public List<Clip> Visible { get; } = [];
    public int Total { get; }
    public int Screenshots { get; }
    public IReadOnlyDictionary<string, int> Collections => _collections;

    public ClipIndex(IEnumerable<Clip> clips, ClipFilter filter, bool starredOnly, string query)
    {
        var needle = query.Trim();
        foreach (var clip in clips)
        {
            Total++;
            _kinds[clip.Kind] = _kinds.GetValueOrDefault(clip.Kind) + 1;
            if (clip.IsScreenshot) Screenshots++;
            if (clip.Category is { } category) _collections[category] = _collections.GetValueOrDefault(category) + 1;

            if (starredOnly && !clip.IsPinned) continue;
            var isWanted = filter switch
            {
                ClipFilter.Screenshots => clip.IsScreenshot,
                ClipFilter.OfKind f => clip.Kind == f.Kind,
                ClipFilter.InCollection f => clip.Category == f.Name,
                _ => true,
            };
            if (!isWanted || (needle.Length > 0 && !clip.Matches(needle))) continue;
            Visible.Add(clip);
        }
    }

    public int Count(ClipFilter filter) => filter switch
    {
        ClipFilter.Screenshots => Screenshots,
        ClipFilter.OfKind f => _kinds.GetValueOrDefault(f.Kind),
        ClipFilter.InCollection f => _collections.GetValueOrDefault(f.Name),
        _ => Total,
    };
}
