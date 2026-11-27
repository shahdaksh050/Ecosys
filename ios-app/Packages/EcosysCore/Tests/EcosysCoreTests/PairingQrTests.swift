import Foundation
import XCTest
@testable import EcosysCore

final class PairingQrTests: XCTestCase {
    func testRoundTripPreservesSpecialCharactersAndLeadingZeroCode() throws {
        let pk = try XCTUnwrap(Data(base64Encoded: "hSDwCYkwp1R0i33ctD73Wg2/Og0mOBr066SpjqqbTmo="))
        let original = try PairingQrPayload(
            deviceId: "550e8400-e29b-41d4-a716-446655440000",
            deviceName: "Daksh's iPhone 16 Pro & Studio",
            port: 8443,
            publicKey: pk,
            pairingCode: "004219"
        )

        let uri = original.toUriString()
        let parsed = try PairingQrPayload.parse(uri)
        XCTAssertEqual(parsed, original)
        XCTAssertEqual(parsed.pairingCode, "004219")
    }

    func testRejectsMalformedPairingUris() {
        let badUris = [
            "",
            "https://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456",
            "ecosys://other?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456",
            "ecosys://pair?v=2&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456",
            "ecosys://pair?v=1&id=bad-uuid&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456",
            "ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=0&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456",
            "ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%3D&code=123456",
            "ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=12345"
        ]

        for uri in badUris {
            XCTAssertThrowsError(try PairingQrPayload.parse(uri), "Expected rejection for: \(uri)")
        }
    }
}
