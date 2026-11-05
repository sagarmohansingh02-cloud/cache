import Foundation

/// Content Credentials (C2PA): the signed record AI image tools — ChatGPT,
/// Adobe Firefly, Gemini, Copilot — embed in every image they generate.
///
/// It is how an image saved from ChatGPT's "Download a copy" is recognised
/// in whatever folder it lands: the app writes no download marks, but the
/// image says it was made by a trained model, and by which tool.
///
/// Only the file's structure is walked — chunk and segment headers, a few
/// bytes each — until the record turns up, so a render writing hundreds of
/// frames costs almost nothing.
enum ContentCredentials {
    /// The tool that generated the image, if the image says it is AI-made;
    /// nil for anything else.
    nonisolated static func aiTool(atPath path: String) -> String? {
        guard let handle = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? handle.close() }
        guard let manifest = manifest(in: handle),
              manifest.range(of: Data("c2pa".utf8)) != nil,
              // The IPTC source types for AI output, plain and composited.
              manifest.range(of: Data("rainedAlgorithmicMedia".utf8)) != nil
        else { return nil }
        return toolName(in: manifest) ?? "AI image"
    }

    /// The largest record worth reading. ChatGPT's is about 22 KB.
    private static let largestManifest = 1_024 * 1_024

    private static func manifest(in handle: FileHandle) -> Data? {
        guard let head = try? handle.read(upToCount: 12), head.count >= 12 else { return nil }
        let bytes = [UInt8](head)
        if bytes.starts(with: [0x89, 0x50, 0x4E, 0x47]) { return pngManifest(handle) }
        if bytes.starts(with: [0xFF, 0xD8]) { return jpegManifest(handle) }
        if bytes.starts(with: Array("RIFF".utf8)), Array(bytes[8..<12]) == Array("WEBP".utf8) { return webpManifest(handle) }
        return nil
    }

    /// PNG keeps the record in a `caBX` chunk. Every other chunk is skipped
    /// by its length, without reading it.
    private static func pngManifest(_ handle: FileHandle) -> Data? {
        var offset: UInt64 = 8
        for _ in 0..<2_000 {
            guard (try? handle.seek(toOffset: offset)) != nil,
                  let header = try? handle.read(upToCount: 8), header.count == 8
            else { return nil }
            let length = UInt64(header[0]) << 24 | UInt64(header[1]) << 16 | UInt64(header[2]) << 8 | UInt64(header[3])
            let type = String(decoding: header[4..<8], as: UTF8.self)
            if type == "caBX" {
                guard length <= largestManifest else { return nil }
                return try? handle.read(upToCount: Int(length))
            }
            if type == "IEND" { return nil }
            offset += 12 + length
        }
        return nil
    }

    /// JPEG keeps it in APP11 segments, before the picture data starts.
    private static func jpegManifest(_ handle: FileHandle) -> Data? {
        var offset: UInt64 = 2
        var found = Data()
        for _ in 0..<500 {
            guard (try? handle.seek(toOffset: offset)) != nil,
                  let header = try? handle.read(upToCount: 4), header.count == 4, header[0] == 0xFF
            else { break }
            let marker = header[1]
            // Start of scan or end of image: no more metadata ahead.
            if marker == 0xDA || marker == 0xD9 { break }
            let length = UInt64(header[2]) << 8 | UInt64(header[3])
            guard length >= 2 else { break }
            if marker == 0xEB, found.count < largestManifest, let segment = try? handle.read(upToCount: Int(length) - 2) {
                found.append(segment)
            }
            offset += 2 + length
        }
        return found.isEmpty ? nil : found
    }

    /// WebP keeps it in a `C2PA` chunk of the RIFF container.
    private static func webpManifest(_ handle: FileHandle) -> Data? {
        var offset: UInt64 = 12
        for _ in 0..<200 {
            guard (try? handle.seek(toOffset: offset)) != nil,
                  let header = try? handle.read(upToCount: 8), header.count == 8
            else { return nil }
            let type = String(decoding: header[0..<4], as: UTF8.self)
            let length = UInt64(header[4]) | UInt64(header[5]) << 8 | UInt64(header[6]) << 16 | UInt64(header[7]) << 24
            if type == "C2PA" {
                guard length <= largestManifest else { return nil }
                return try? handle.read(upToCount: Int(length))
            }
            offset += 8 + length + (length & 1)
        }
        return nil
    }

    /// The `softwareAgent` the record names — "ChatGPT" — read from its CBOR
    /// text; else the company behind the signature.
    private static func toolName(in manifest: Data) -> String? {
        let bytes = [UInt8](manifest)
        let agentKey = Array("softwareAgent".utf8)
        let nameKey: [UInt8] = [0x64] + Array("name".utf8)
        if let agent = bytes.firstRange(of: agentKey) {
            let window = bytes[agent.upperBound..<min(bytes.count, agent.upperBound + 96)]
            if let key = window.firstRange(of: nameKey), key.upperBound < bytes.count {
                // A short CBOR text string: one byte, 0x60 plus its length.
                let lead = bytes[key.upperBound]
                let length = lead >= 0x61 && lead <= 0x77 ? Int(lead - 0x60) : 0
                let start = key.upperBound + 1
                if length > 0, start + length <= bytes.count,
                   let name = String(bytes: bytes[start..<start + length], encoding: .utf8),
                   !name.trimmingCharacters(in: .whitespaces).isEmpty {
                    return name
                }
            }
        }
        for (signer, tool) in [("OpenAI", "ChatGPT"), ("Adobe", "Adobe Firefly"), ("Google", "Gemini"), ("Microsoft", "Copilot")]
        where bytes.firstRange(of: Array(signer.utf8)) != nil {
            return tool
        }
        return nil
    }
}
