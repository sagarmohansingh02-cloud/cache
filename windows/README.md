# Cache for Windows

A clipboard, screenshot and downloads history for Windows, in a panel at the top
of your screen. The same app as [Cache for Mac](../README.md), written for
Windows from scratch.

Press **Ctrl+Shift+V** and everything you copied is there: text, links, colors,
code, files, images and screenshots, with the text inside your screenshots
searchable. What you download waits on a tab of its own.

Everything stays on your PC: no account, no sync and no network requests. What a
password manager marks as private is never saved.

---

## Install

Requires **Windows 11, or Windows 10 version 2004 or later**, on a 64-bit PC.

1. Download **`Cache-Setup-1.1.0.exe`** from
   [the Windows release](https://github.com/sagarmohansingh02-cloud/cache/releases/tag/windows-v1.1.0).
2. Open it. Cache isn't signed with a paid certificate yet, so Windows may say
   *Windows protected your PC*. Click **More info**, then **Run anyway**.
3. Cache installs for you alone, with no administrator prompt, and opens.

Prefer not to install? The zip on the same page runs from any folder. To remove
Cache, use **Settings → Apps → Installed apps**; it asks whether to delete your
history too.

---

## What it does

**Opens from anywhere.** Ctrl+Shift+V drops the panel down with the search field
ready. Some apps use that shortcut for *paste as plain text*, so Settings has
four others. Or move the pointer onto the small dot at the middle of the screen's
top edge, and Cache opens by itself. The dot hides while a film or a game fills
the screen, and there is a switch for it in Settings.

**Catches every screenshot.** Win+Shift+S, Print Screen and Win+PrtScn all land
in Cache. Windows both copies and saves a screenshot; Cache recognises the two as
one and keeps a single card.

**Reads your screenshots.** The text in every image is read on your PC, with the
recogniser built into Windows, so a receipt turns up by anything printed on it.

**Keeps every download at hand.** Windows marks files that come from the internet,
and Cache looks for that mark in all of your own folders, not only in Downloads.
Drag a card out and a copy lands there; the original stays where it was. Move or
rename the file and its card follows. A folder on a USB drive is watched only if
you add it in Settings, and Windows can't eject the drive until you remove it there.

**Knows what things are.** Links, colors, code, files and images each get their
own filter. A color shows as a swatch, with HEX, RGB, HSL and CMYK one click away.

**Collections and stars.** Right-click a card to file it. Starred cards survive
Clear History and the history limit.

**Deletes with a way back.** The card goes at once, and Undo brings it back for a
few seconds after.

---

## Keyboard

| | |
|---|---|
| `Ctrl+Shift+V` | Open Cache with the search field ready |
| `←` `→` | Move between cards |
| `Enter` | Copy the selected card, or the first one |
| `Ctrl+1` – `Ctrl+9` | Copy one of the first nine (hold `Ctrl` to see which) |
| `Space` | Preview the selected card |
| `Delete` | Delete the selected card |
| `Ctrl+Z` | Undo a delete |
| `Ctrl+S` | Star the selected card |
| `Tab` | Switch between Clipboard and Downloads |
| `Ctrl+,` | Settings |
| `Esc` | Close the preview, then clear the search, then close |

---

## Privacy

Password managers mark what they copy as private. Cache checks for those marks
before it reads the copy, and skips it. It checks for
`ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore`,
`CanIncludeInClipboardHistory` and `CanUploadToCloudClipboard`; if a mark can't
be read, the copy is skipped too. The code is in
[ClipboardPrivacy.cs](src/Cache.Core/ClipboardPrivacy.cs).

**What it can't know.** This depends on the app marking the copy. A password
manager's browser extension copies through the browser, which may not mark it, and
a password copied out of a plain text file looks like any other text. If you copy
passwords that way, delete the card, use **Settings → Ignore an app**, or pause
capture first.

Everything is kept in `%LOCALAPPDATA%\Cache`. There is no networking code. If the
history file is ever damaged, Cache starts a new one and leaves the old one beside
it, named `Cache.db.unreadable-…`, with its pictures. Delete it if you don't want it.

---

## Not in the Windows version yet

- Downloads still in progress don't show until they finish.
- Downloads aren't grouped by the app that saved them, because Windows records
  the website a file came from but not the app.
- Dragging out several downloads at once.

---

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, for the
installer, [Inno Setup](https://jrsoftware.org/isinfo.php).

```powershell
dotnet run --project windows/tests/Cache.Tests     # the tests
dotnet run --project windows/src/Cache.App         # the app
powershell -ExecutionPolicy Bypass -File windows/build.ps1   # the installer and the zip
```

To try a build without touching the history you use every day, point it at
another folder first: `$env:CACHE_DATA_DIR = "$env:TEMP\cache-dev"`.

| Folder | What is in it |
|---|---|
| `src/Cache.Core` | Everything without a window: capture, search, storage, text recognition, downloads |
| `src/Cache.App` | The panel, Settings and the tray icon |
| `tests/Cache.Tests` | Tests, most of them against the real Windows clipboard and file system |
| `installer` | The installer |

C# · .NET 10 · WinUI 3 · SQLite · Windows.Media.Ocr
