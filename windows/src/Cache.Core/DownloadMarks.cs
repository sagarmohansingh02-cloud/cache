namespace Cache.Core;

/// <summary>
/// What Windows writes beside a downloaded file: a small hidden note named
/// <c>Zone.Identifier</c>, saying it came from the internet and often from
/// where. Browsers, mail and chat apps all leave it — which is how a download
/// is recognised in any folder, not only in Downloads.
/// </summary>
public sealed record DownloadMarks(int? Zone, string? HostUrl, string? ReferrerUrl)
{
    public static readonly DownloadMarks None = new(null, null, null);

    /// <summary>3 is the internet, 4 is a restricted site.</summary>
    public bool IsDownload => Zone is 3 or 4 && !IsUnpacked;

    /// <summary>Unpacking a downloaded archive marks every file inside, naming the archive. The archive is the download; these aren't.</summary>
    private bool IsUnpacked => ReferrerUrl is { Length: > 2 } from && (from[1] == ':' || from.StartsWith(@"\\", StringComparison.Ordinal) || from.StartsWith("file:", StringComparison.OrdinalIgnoreCase));

    /// <summary>"drive.google.com". The page names the site better than the server behind the file does.</summary>
    public string? Site => HostOf(ReferrerUrl) ?? HostOf(HostUrl);

    public static DownloadMarks Read(string path)
    {
        try
        {
            using var stream = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var buffer = new char[8_192];
            return Parse(new string(buffer, 0, reader.ReadBlock(buffer)));
        }
        // Most files have no such note, and drives like FAT can't hold one.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return None; }
    }

    internal static DownloadMarks Parse(string contents)
    {
        int? zone = null;
        string? host = null, referrer = null;
        foreach (var line in contents.Split('\n', StringSplitOptions.TrimEntries))
        {
            var equals = line.IndexOf('=');
            if (equals < 0) continue;
            var value = line[(equals + 1)..].Trim();
            switch (line[..equals].Trim().ToUpperInvariant())
            {
                case "ZONEID": zone = int.TryParse(value, out var number) ? number : null; break;
                case "HOSTURL": host = value; break;
                case "REFERRERURL": referrer = value; break;
            }
        }
        return new DownloadMarks(zone, host, referrer);
    }

    private static string? HostOf(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }
}
