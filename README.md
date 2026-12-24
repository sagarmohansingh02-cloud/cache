# Cache

A clipboard, screenshot and downloads history for macOS that lives in the notch.

Copy something and it is kept. Take a screenshot and it is kept too. Move your
pointer to the notch and it all comes back — text, links, colours, code, files,
images and screenshots, with the text inside your screenshots searchable.

Everything you download waits there too, on a tab of its own: from any app,
saved into any folder, ready to drag where it goes.

Everything stays on your Mac. No account, no sync, no network requests, and
passwords are never saved.

<p align="center"><img src="docs/cache-demo.gif" width="560" alt="Cache: take a screenshot of a receipt, press Control-Command-V, type 4471, and the receipt comes back with its text recognised"></p>

**On Windows?** Cache is there too: [Cache for Windows](windows/README.md),
[download the installer](https://github.com/sagarmohansingh02-cloud/cache/releases/tag/windows-v1.1.0).

**Launch films:** [Cache 2.2 — Downloads](media/launch/cache-2.2-downloads.mp4) (34 s) ·
[Not just a clipboard](media/launch/cache-not-just-a-clipboard.mp4) (36 s)

---

## What it does

**Lives in the notch.** Move the pointer into the notch and the notch itself
grows into a black panel: search on the left, your history below, one card per
clip. On displays without a notch it unrolls from the middle of the menu bar.

**Catches every screenshot.** New screenshots are filed the moment macOS saves
them — recognised by the marker macOS writes on every capture, so nothing waits
on Spotlight. Cache follows your screenshot folder if you move it, and picks up
screenshots you took while it wasn't running.

**Reads your screenshots.** Every image goes through on-device text recognition,
so a screenshot of a receipt is findable by anything printed on it. The preview
shows that text beside the picture, ready to copy.

**Keeps every download at hand.** The Downloads tab shows what you download
from any app — browsers, ChatGPT, WhatsApp, Slack, AirDrop — wherever it was
saved, newest first. Drag a card into a Finder folder, an editing app or a
message and a copy lands there; the original stays where it was. Cache only
remembers where each file is, never a copy of it.

**Lets you choose what shows.** Settings lists every app your downloads come
from, each with its own switch, and **Clear All** empties the shelf when it gets
crowded. Your files are never touched.

**Scrolls the way you do.** Swipe sideways on a trackpad, swipe up and down, or
turn a mouse wheel — the strip moves through your whole history either way.

**Confirms every copy.** The notch widens for a moment with a glimpse of what you
just copied, then settles back. Turn it off in Settings if you'd rather not see it.

**Knows what things are.** Text, links, colours, code, files and images are
detected and filtered separately. Colours show as swatches, with HEX / RGB / HSL
/ CMYK one click away.

**Collections and stars.** File clips into your own collections; star the ones
that should survive Clear History.

**Deletes with a way back.** Hover a card and click the trash, or press `⌘⌫`.
The card goes at once, and Undo brings it back for a few seconds after — so
nothing asks "Are you sure?". On the Downloads tab it works the same way: the
card leaves the shelf and the file stays where it is.

**Starts with your Mac.** Installed in /Applications, Cache adds itself as a login
item on first launch, so capture never silently stops after a restart. Switch
it off in Settings.

---

## Install

For Windows, see [windows/README.md](windows/README.md#install). For the Mac:

Requires **macOS 14 (Sonoma) or later**. Built and tested on macOS 26.

### Download

Grab the latest **`Cache-2.2.0.dmg`** from
[Releases](https://github.com/sagarmohansingh02-cloud/cache/releases), open it,
and drag Cache onto Applications.

This build is not signed with a paid Apple Developer certificate, so macOS
blocks the first launch. You approve it once:

**macOS 15 (Sequoia) and later**
1. Open Cache. macOS says it can't verify the app — click **Done**.
2. Open **System Settings → Privacy & Security** and scroll to the bottom.
3. Next to *"Cache" was blocked*, click **Open Anyway**, enter your password,
   then click **Open**.

**macOS 14 (Sonoma)** — right-click **Cache.app → Open** and confirm.

Or skip the dialogs from Terminal:
`xattr -dr com.apple.quarantine /Applications/Cache.app`

macOS then asks whether Cache may open your Desktop, Documents and Downloads
folders, where screenshots and downloads land. Allow them, and both start
arriving.

### Build the installer yourself

```bash
./scripts/make-dmg.sh
```

Builds Release and writes `dist/Cache-<version>.dmg`.

### From source

```bash
brew install xcodegen
git clone https://github.com/sagarmohansingh02-cloud/cache.git
cd cache
xcodegen generate
xcodebuild -project Cache.xcodeproj -scheme Cache -configuration Release build
cp -R ~/Library/Developer/Xcode/DerivedData/Cache-*/Build/Products/Release/Cache.app /Applications/
open /Applications/Cache.app
```

Debug builds run as `com.sagarmohansingh.cache.dev`, with their own history and
settings, so running from Xcode never touches the copy you use every day.

There is no Dock icon by design — move your pointer into the notch, press ⌃⌘V,
or use the clipboard icon in the menu bar.

### If macOS says the app is damaged or from an unidentified developer

Unsigned builds trip Gatekeeper. On macOS 15 and later use **System Settings →
Privacy & Security → Open Anyway**; on macOS 14 right-click the app → **Open**. Or:

```bash
xattr -dr com.apple.quarantine /Applications/Cache.app
```

To stop macOS re-asking for permissions on every rebuild, see
[PERMISSIONS.md](PERMISSIONS.md) — a free self-signed certificate fixes it.

---

## Screenshots

Cache reads your macOS screenshot location from
`com.apple.screencapture location` — the folder set in the Screenshot app
(⇧⌘5 → Options) — so it follows wherever you save them: Desktop,
`~/Screenshots`, a Dropbox folder, anywhere. Move it and Cache follows within a
few seconds, without a restart. Tools that save somewhere else, like CleanShot,
can be pointed at with **Settings → Screenshots → Choose Folder…**

In a folder of its own, every new picture counts as a screenshot. In a folder
you keep other things in, like the Desktop, only real screen captures are filed.

If macOS is blocking the folder, the notch says so and **Allow Access** takes you
straight to the setting. Prefer not to grant access at all? Point macOS
somewhere unprotected and no permission is needed:

```bash
mkdir -p ~/Screenshots
defaults write com.apple.screencapture location ~/Screenshots
killall SystemUIServer
```

---

## Downloads

A file counts as a download by what macOS writes on it, not by the folder it
lands in. Browsers, AirDrop, Mail, Messages, WhatsApp and Slack mark every file
they save with where it came from, so Cache finds those files in any folder and
on any drive — a project folder, the Desktop, an external disk.

ChatGPT's **Download a copy** leaves no such mark, but its images carry Content
Credentials naming the tool that made them, and Cache reads those. Apps that
mark nothing at all, like most video downloaders, are caught by folder instead:
anything new in Downloads counts, and **Settings → Show Downloads From → Add
Folder…** watches any other folder the same way.

Cache keeps only where each file is. Move or rename one in the Finder and its
card follows; delete the file and the card goes. Dragging a card out always
copies, so the original never leaves the folder it was saved to.

**Settings → Show Downloads From** lists every app with a switch. Switch one off
and its downloads leave the notch at once, and new ones from it aren't kept;
switch it back on and the earlier ones return. The trash button on a card, `⌘⌫`
and **Clear All** only take cards off the shelf. To get rid of the file itself,
right-click the card → **Move File to Trash**.

---

## Privacy

Passwords are never saved — items marked concealed by password managers are
skipped before they are read. Everything is stored locally. There is no network
access of any kind, and no keystroke monitoring.

Full detail in [PRIVACY.md](PRIVACY.md) and [PERMISSIONS.md](PERMISSIONS.md).

---

## Keyboard

| | |
|---|---|
| `⌃⌘V` | Open Cache with the search field ready (configurable) |
| `←` `→` | Move between cards |
| `⏎` | Copy the selected card |
| `⌘1` – `⌘9` | Copy one of the first nine cards (hold `⌘` to see which) |
| `Space` | Preview the selected card |
| `⌘⌫` | Delete the selected card |
| `⌘Z` | Undo a delete, for a few seconds after |
| `⌘F` | Search |
| `Tab` | Switch between Clipboard and Downloads |
| `Esc` | Close the preview, then clear the search, then close |

Click a card to copy it; the panel gets out of the way so `⌘V` lands where you
were working. Hover a card to preview, star or delete it. Drag a card out to drop
it into any app. Right-click for everything else.

On the Downloads tab, click a card to open the file, or drag it out to copy it
anywhere. `⏎` opens the selected download, `⌘C` copies the file so `⌘V` pastes
it into a Finder window or a message, and `⌘-click` picks several to drag out
together.

---

## Built with

Swift · SwiftUI · AppKit · SwiftData · Vision · FSEvents ·
[KeyboardShortcuts](https://github.com/sindresorhus/KeyboardShortcuts)

Project files are generated by [XcodeGen](https://github.com/yonaskolb/XcodeGen)
from `project.yml` — do not edit the `.xcodeproj` directly, it is regenerated.

The Windows app is its own code, in [windows](windows): C# · .NET 10 · WinUI 3 ·
SQLite · Windows.Media.Ocr.

## Licence

MIT. See [LICENSE](LICENSE).
