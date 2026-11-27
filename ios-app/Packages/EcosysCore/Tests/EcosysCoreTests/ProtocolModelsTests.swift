import XCTest
@testable import EcosysCore

final class ProtocolModelsTests: XCTestCase {
    func testMessageTypeCountAndRawValues() throws {
        XCTAssertEqual(EcosysMessageType.allCases.count, 14)
        XCTAssertEqual(EcosysMessageType.pairHello.rawValue, "pair.hello")
        XCTAssertEqual(EcosysMessageType.sketchResult.rawValue, "sketch.result")

        struct EnvelopeSchemaPartial: Decodable {
            struct Props: Decodable {
                struct TypeProp: Decodable {
                    let `enum`: [String]
                }
                let type: TypeProp
            }
            let properties: Props
        }

        let schema = try TestVectorLoader.loadJson(EnvelopeSchemaPartial.self, fileName: "envelope_v1.schema.json")
        let actualRawValues = Set(EcosysMessageType.allCases.map(\.rawValue))
        XCTAssertEqual(Set(schema.properties.type.enum), actualRawValues)
        XCTAssertEqual(schema.properties.type.enum.count, 14)
    }

    func testChunkUploadHeadersMatchExpectedConstants() {
        XCTAssertEqual(ChunkUploadHeaders.device, "X-Ecosys-Device")
        XCTAssertEqual(ChunkUploadHeaders.fileId, "X-Ecosys-File-Id")
        XCTAssertEqual(ChunkUploadHeaders.offset, "X-Ecosys-Offset")
        XCTAssertEqual(ChunkUploadHeaders.chunkSha256, "X-Ecosys-Chunk-Sha256")
        XCTAssertEqual(ChunkUploadHeaders.signature, "X-Ecosys-Signature")
    }

    func testProtocolJsonFieldNamesMatchSchema() throws {
        let handoff = HandoffOpenPayload(kind: "maps", value: "https://maps.apple.com/?q=Cupertino", title: "Cupertino")
        let data = try JSONEncoder().encode(handoff)
        let jsonObject = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        XCTAssertEqual(jsonObject["kind"] as? String, "maps")
        XCTAssertEqual(jsonObject["value"] as? String, "https://maps.apple.com/?q=Cupertino")
        XCTAssertEqual(jsonObject["title"] as? String, "Cupertino")

        let clipboard = ClipboardSyncPayload(
            changeId: "c-1",
            contentType: "text/plain",
            text: "copied",
            dataB64: nil,
            originDeviceId: "dev-1",
            createdAtMs: 123456
        )
        let clipObj = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(clipboard)) as? [String: Any])
        XCTAssertEqual(clipObj["changeId"] as? String, "c-1")
        XCTAssertEqual(clipObj["originDeviceId"] as? String, "dev-1")
        XCTAssertEqual(clipObj["createdAtMs"] as? Int64, 123456)
    }
}
