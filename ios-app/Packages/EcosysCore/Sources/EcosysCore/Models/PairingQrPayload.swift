import Foundation

public enum PairingQrError: Error, Sendable, Equatable {
    case invalidUri
    case unsupportedSchemeOrHost
    case invalidVersion
    case invalidDeviceId
    case invalidDeviceName
    case invalidPort
    case invalidPublicKey
    case invalidPairingCode
}

public struct PairingQrPayload: Sendable, Equatable {
    public static let currentVersion = 1
    public static let scheme = "ecosys"
    public static let host = "pair"

    public let version: Int
    public let deviceId: String
    public let deviceName: String
    public let port: UInt16
    public let publicKey: Data
    public let pairingCode: String

    private static let unreservedChars = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-._~"))

    public var publicKeyBase64: String {
        publicKey.base64EncodedString()
    }

    public init(
        version: Int = PairingQrPayload.currentVersion,
        deviceId: String,
        deviceName: String,
        port: UInt16,
        publicKey: Data,
        pairingCode: String
    ) throws {
        guard version == Self.currentVersion else {
            throw PairingQrError.invalidVersion
        }
        guard let uuid = UUID(uuidString: deviceId) else {
            throw PairingQrError.invalidDeviceId
        }
        let trimmedName = deviceName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedName.isEmpty, trimmedName.count <= 64 else {
            throw PairingQrError.invalidDeviceName
        }
        guard port >= 1 else {
            throw PairingQrError.invalidPort
        }
        guard publicKey.count == EcosysCrypto.keyLength, !EcosysCrypto.isAllZero(publicKey) else {
            throw PairingQrError.invalidPublicKey
        }
        guard Self.isSixAsciiDigits(pairingCode) else {
            throw PairingQrError.invalidPairingCode
        }

        self.version = version
        self.deviceId = uuid.uuidString.lowercased()
        self.deviceName = trimmedName
        self.port = port
        self.publicKey = publicKey
        self.pairingCode = pairingCode
    }

    public func toUriString() -> String {
        let escapedId = escapeRfc3986(deviceId)
        let escapedName = escapeRfc3986(deviceName)
        let escapedPk = escapeRfc3986(publicKeyBase64)
        return "\(Self.scheme)://\(Self.host)?v=\(version)&id=\(escapedId)&name=\(escapedName)&port=\(port)&pk=\(escapedPk)&code=\(pairingCode)"
    }

    public static func parse(_ uriString: String) throws -> PairingQrPayload {
        let trimmed = uriString.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              let components = URLComponents(string: trimmed) else {
            throw PairingQrError.invalidUri
        }

        guard components.scheme?.lowercased() == scheme,
              components.host?.lowercased() == host else {
            throw PairingQrError.unsupportedSchemeOrHost
        }

        guard let items = components.queryItems, !items.isEmpty else {
            throw PairingQrError.invalidUri
        }

        var params: [String: String] = [:]
        for item in items {
            if let value = item.value {
                params[item.name] = value
            }
        }

        guard let vStr = params["v"], let vInt = Int(vStr), vInt == currentVersion else {
            throw PairingQrError.invalidVersion
        }
        guard let idStr = params["id"], idStr.count == 36, UUID(uuidString: idStr) != nil else {
            throw PairingQrError.invalidDeviceId
        }
        guard let nameStr = params["name"] else {
            throw PairingQrError.invalidDeviceName
        }
        guard let portStr = params["port"], let portVal = Int(portStr), portVal >= 1, portVal <= 65535 else {
            throw PairingQrError.invalidPort
        }
        guard let pkStr = params["pk"], let pkData = Data(base64Encoded: pkStr) else {
            throw PairingQrError.invalidPublicKey
        }
        guard let codeStr = params["code"] else {
            throw PairingQrError.invalidPairingCode
        }

        return try PairingQrPayload(
            version: vInt,
            deviceId: idStr,
            deviceName: nameStr,
            port: UInt16(portVal),
            publicKey: pkData,
            pairingCode: codeStr
        )
    }

    private func escapeRfc3986(_ value: String) -> String {
        value.addingPercentEncoding(withAllowedCharacters: Self.unreservedChars) ?? value
    }

    private static func isSixAsciiDigits(_ value: String) -> Bool {
        guard value.count == 6 else { return false }
        return value.unicodeScalars.allSatisfy { $0.value >= 48 && $0.value <= 57 }
    }
}
