import XCTest
@testable import EcosysCore

private struct OtpVectorCase: Decodable {
    let id: String
    let sender: String
    let title: String
    let body: String
    let expectedCode: String?
}

final class OtpExtractorTests: XCTestCase {
    func testCanonicalOtpVectorsMatch() throws {
        let cases = try TestVectorLoader.loadJson([OtpVectorCase].self, fileName: "otp_vectors.json")
        XCTAssertGreaterThanOrEqual(cases.count, 24)

        for item in cases {
            let result = OtpExtractor.extract(sender: item.sender, title: item.title, body: item.body)
            XCTAssertEqual(result?.code, item.expectedCode, "Mismatch on vector \(item.id)")
        }
    }

    func testEmptyInputsReturnNil() {
        XCTAssertNil(OtpExtractor.extractCode(nil))
        XCTAssertNil(OtpExtractor.extractCode(""))
        XCTAssertNil(OtpExtractor.extractCode("   \n\t  "))
    }
}
