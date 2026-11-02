import Foundation

/// Whether Cache can read a folder, and the spelling of its path the file
/// system uses — shared by the screenshot and downloads watchers.
enum FolderAccess {
    enum Result { case readable, denied, missing }

    /// Lists the folder once to find out. Call it off the main thread: the
    /// first touch of a protected folder is what makes macOS show its
    /// permission prompt, and the call blocks until the user answers.
    nonisolated static func probe(_ folder: URL) -> Result {
        do {
            _ = try FileManager.default.contentsOfDirectory(atPath: folder.path)
            return .readable
        } catch let error as NSError {
            let underlying = error.userInfo[NSUnderlyingErrorKey] as? NSError
            let missing = error.code == NSFileReadNoSuchFileError
                || error.code == NSFileNoSuchFileError
                || (underlying?.domain == NSPOSIXErrorDomain
                    && (underlying?.code == Int(ENOENT) || underlying?.code == Int(ENOTDIR)))
            return missing ? .missing : .denied
        }
    }

    /// The path FSEvents will report: symlinks resolved, `/tmp` spelled
    /// `/private/tmp`. `URL.resolvingSymlinksInPath()` does the opposite for
    /// `/private`, which is why this goes to `realpath` directly.
    nonisolated static func canonicalPath(of url: URL) -> String {
        guard let resolved = realpath(url.path, nil) else { return url.standardizedFileURL.path }
        defer { free(resolved) }
        return String(cString: resolved)
    }
}
