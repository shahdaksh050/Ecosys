import Foundation

enum TestVectorLoader {
    static func locateSchemasDirectory() throws -> URL {
        if let envDir = ProcessInfo.processInfo.environment["ECOSYS_SCHEMAS_DIR"], !envDir.isEmpty {
            let url = URL(fileURLWithPath: envDir, isDirectory: true)
            if FileManager.default.fileExists(atPath: url.path) {
                return url
            }
        }

        var current = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        for _ in 0..<10 {
            let candidate = current
                .appendingPathComponent("shared", isDirectory: true)
                .appendingPathComponent("schemas", isDirectory: true)
            if FileManager.default.fileExists(atPath: candidate.path) {
                return candidate
            }
            current.deleteLastPathComponent()
        }

        throw NSError(
            domain: "EcosysCoreTests",
            code: 1,
            userInfo: [NSLocalizedDescriptionKey: "Unable to locate shared/schemas directory from \(#filePath)"]
        )
    }

    static func loadJson<T: Decodable>(_ type: T.Type, fileName: String) throws -> T {
        let dir = try locateSchemasDirectory()
        let fileUrl = dir.appendingPathComponent(fileName)
        let data = try Data(contentsOf: fileUrl)
        return try JSONDecoder().decode(type, from: data)
    }
}
