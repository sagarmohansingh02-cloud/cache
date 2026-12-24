namespace Cache.Core;

/// <summary>What a file is, by its extension.</summary>
public enum DownloadKind
{
    Image,
    Video,
    Audio,
    Document,
    Archive,
    App,
    Other,
}

public static class DownloadKindExtensions
{
    public static string PluralName(this DownloadKind kind) => kind switch
    {
        DownloadKind.Image => "Images",
        DownloadKind.Video => "Videos",
        DownloadKind.Audio => "Audio",
        DownloadKind.Document => "Documents",
        DownloadKind.Archive => "Archives",
        DownloadKind.App => "Apps",
        _ => "Other",
    };
}

public static class FileTypes
{
    private static readonly HashSet<string> Images = Set("png jpg jpeg jfif gif bmp webp heic heif avif tif tiff ico svg psd raw cr2 cr3 nef arw dng jxl");
    private static readonly HashSet<string> Videos = Set("mp4 mov mkv avi webm m4v wmv mpg mpeg 3gp mts m2ts flv");
    private static readonly HashSet<string> Audio = Set("mp3 wav m4a aac flac ogg opus wma aiff aif mid");
    private static readonly HashSet<string> Documents = Set("pdf doc docx xls xlsx xlsm ppt pptx txt md rtf csv odt ods odp epub html htm pages numbers key json xml");
    private static readonly HashSet<string> Archives = Set("zip rar 7z tar gz tgz bz2 xz zst iso cab");

    /// <summary>Installers, and everything else that runs when it is opened: scripts, shortcuts and files that change Windows.</summary>
    private static readonly HashSet<string> Apps = Set(
        "exe msi msp msix msixbundle appx appxbundle appinstaller application appref-ms apk dmg pkg com scr pif cpl msc jar jnlp "
        + "bat cmd ps1 psm1 vbs vbe js jse wsf wsh hta py pyw reg lnk url chm settingcontent-ms diagcab");

    /// <summary>Pictures Windows can decode by itself, so they can be shown and stored.</summary>
    private static readonly HashSet<string> Decodable = Set("png jpg jpeg jfif gif bmp webp heic heif tif tiff ico");

    /// <summary>Names browsers and other apps download under before the file is finished.</summary>
    private static readonly HashSet<string> Partial = Set("crdownload part partial opdownload download tmp temp !ut aria2 ytdl");

    private static HashSet<string> Set(string list) => new(list.Split(' '), StringComparer.OrdinalIgnoreCase);

    public static string Extension(string path) => Path.GetExtension(path).TrimStart('.');

    public static bool IsImage(string path) => Decodable.Contains(Extension(path));

    public static bool IsPartial(string path) => Partial.Contains(Extension(path));

    public static DownloadKind KindOf(string path)
    {
        var ext = Extension(path);
        if (Images.Contains(ext)) return DownloadKind.Image;
        if (Videos.Contains(ext)) return DownloadKind.Video;
        if (Audio.Contains(ext)) return DownloadKind.Audio;
        if (Documents.Contains(ext)) return DownloadKind.Document;
        if (Archives.Contains(ext)) return DownloadKind.Archive;
        if (Apps.Contains(ext)) return DownloadKind.App;
        return DownloadKind.Other;
    }
}
