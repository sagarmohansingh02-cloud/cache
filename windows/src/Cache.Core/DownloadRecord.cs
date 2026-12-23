using System.Text.Json.Serialization;

namespace Cache.Core;

/// <summary>One download on the shelf: where the file is, never a copy of it.</summary>
public sealed class DownloadRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Path { get; set; }
    public required DateTimeOffset AddedAt { get; init; }
    public long ByteSize { get; set; }

    /// <summary>The site it came from, when the browser wrote it down.</summary>
    public string? Site { get; init; }

    public FileIdentity? Identity { get; set; }

    [JsonIgnore] public string Name => System.IO.Path.GetFileName(Path);
    [JsonIgnore] public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
    [JsonIgnore] public string FolderName => System.IO.Path.GetFileName(Folder) is { Length: > 0 } name ? name : Folder;
    [JsonIgnore] public DownloadKind Kind => FileTypes.KindOf(Path);
    [JsonIgnore] public string? SizeLabel => ByteSize > 0 ? ByteLabel.Format(ByteSize) : null;

    public bool Matches(string query) =>
        TextSearch.Contains(Name, query) || TextSearch.Contains(Site, query)
        || TextSearch.Contains(FolderName, query) || TextSearch.Contains(Kind.PluralName(), query);
}
