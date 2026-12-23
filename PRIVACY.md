# Privacy & Terms

Cache is a clipboard manager. It sees everything you copy, so the burden is on it
to be explicit about what happens to that. This document is that statement. It is
written about the Mac app; [Cache for Windows](#cache-for-windows) keeps the same
promises, and what differs is listed there.

---

## The short version

- **Passwords are never saved.**
- **Everything stays on your Mac.** No server, no account, no sync.
- **No network access at all.** Cache makes no requests of any kind.
- **No keystroke monitoring.** It does not watch you type.
- **You can delete all of it**, at any time, permanently.

---

## Passwords are never saved

Password managers mark what they put on the clipboard as *concealed*, using the
pasteboard types `org.nspasteboard.ConcealedType` and
`org.nspasteboard.TransientType`.

Cache checks for those markers **before reading a single byte of content**. If
either is present the item is skipped entirely and never touches the database.
1Password, Bitwarden, Keychain, Dashlane and anything else that follows the
convention are all covered.

The check is the first thing the capture path does, before a single byte of
content is read — see `capture()` in `Cache/ClipboardMonitor.swift`. It has been
in the app since its first commit. A concealed item is skipped permanently
rather than retried, because the pasteboard change counter is banked before the
guard runs.

**The honest limitation:** this relies on the source app marking the item. If you
manually select a password out of a plain text file and copy it, nothing marks it
as secret and Cache cannot know. Use **Settings → Rules** to ignore specific apps
or content types, or **Pause capture**, if you handle secrets that way.

---

## Everything is local

| What | Where |
|---|---|
| Clipboard history | `~/Library/Application Support/com.sagarmohansingh.cache/` |
| Images and screenshots | `.../Clips/` in that same folder — a copy, so the original stays where you saved it |
| Downloads list | `Downloads.json` in that same folder — where each download is, never a copy of it |
| Settings | macOS user defaults |

That is the complete list. Nothing is uploaded, backed up to a service, or shared
between machines. There is no account to create and no telemetry.

To remove everything: **Settings → Clear History**, or delete the folder above.
**Settings → Downloads → Clear All** empties the downloads list; the files
themselves stay where they were saved.

---

## No network access

Cache makes no network requests. It has no analytics, no crash reporting, no
update check, and no remote configuration. You can verify this — run it behind
Little Snitch or check with `nettop`, and you will see nothing.

Text recognition on screenshots runs entirely on-device using Apple's Vision
framework. Images are never uploaded anywhere.

Downloads are recognised from what is already on your disk: the marks macOS
writes on downloaded files, and the Content Credentials inside images made by
AI tools. Nothing is looked up online.

---

## No keystroke monitoring

Clipboard history comes from polling the system pasteboard's change counter,
which is unprivileged and tells us nothing about what you type. Cache does not
request Accessibility or Input Monitoring permission, and does not need them.

---

## Permissions

See [PERMISSIONS.md](PERMISSIONS.md) for the full detail. In short:

- **The screenshot folder** — asked once, so new screenshots can be filed.
  Decline it, or switch *Save screenshots* off, and everything else still works.
- **Desktop, Documents and Downloads** — asked once, so downloads saved there
  show up. Decline any of them, or switch *Show downloads in the notch* off, and
  everything else still works.
- **Login item** — Cache starts with your Mac so capture doesn't stop after a
  restart. Switch off *Open at login* in Settings to remove it.

Cache never asks for Accessibility, Input Monitoring, Screen Recording or Full
Disk Access.

---

## Cache for Windows

The Windows app makes the same promises: no network requests, no account, no
telemetry, and no keystroke monitoring.

**Passwords.** Windows password managers mark a private copy with
`ExcludeClipboardContentFromMonitorProcessing` or `Clipboard Viewer Ignore`, or
by setting `CanIncludeInClipboardHistory` or `CanUploadToCloudClipboard` to 0.
Cache checks for all four before it reads the copy, while it holds the clipboard
open, so nothing can change in between. A mark it can't read counts as private.
See `windows/src/Cache.Core/ClipboardPrivacy.cs`.

The same honest limitation applies as on the Mac: Cache relies on the app marking
the copy. A password manager's browser extension copies through the browser, which
may not mark it, and a password copied out of a plain text file looks like any
other text. Delete the card, use **Settings → Ignore an app**, or pause capture if
you handle passwords that way.

**Where things are.** Everything is in `%LOCALAPPDATA%\Cache`: the history
(`Cache.db`), the pictures (`Clips`), the downloads list (`Downloads.json`), the
settings (`Settings.json`) and, if something went wrong, the last error
(`LastError.txt`). It is never sent anywhere. **Settings → Clear history** empties
the history, and the uninstaller asks whether to delete the folder.

**What it asks Windows for.** Nothing. Cache installs for you alone, runs without
administrator rights, and is told about clipboard changes by Windows instead of
watching keys. *Open Cache when I sign in* adds it to your startup apps, where
Task Manager can switch it off too.

**Text in screenshots** is read by the recogniser built into Windows, on your PC.

---

## Terms

Cache is provided free and as-is, under the MIT licence. There is no warranty. It
is a local utility that stores data on your machine, and you are responsible for
that data the same way you are responsible for any other file on your Mac.

Because everything is local, there is no data controller, no processor, and
nothing to make a subject access request against. Your clipboard history is a
file on your disk.

If you find a security problem, please open an issue.
