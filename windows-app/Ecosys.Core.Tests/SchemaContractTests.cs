using System.Text.Json;
using Ecosys.Core.Protocol;
using Ecosys.Core.Transfer;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class SchemaContractTests
{
    [Fact]
    public void EnvelopeSchema_MessageTypeEnum_MatchesEcosysMessageTypes()
    {
        using JsonDocument doc = TestSchemaLoader.LoadJsonDocument("envelope_v1.schema.json");
        JsonElement enumArr = doc.RootElement
            .GetProperty("properties")
            .GetProperty("type")
            .GetProperty("enum");

        string[] schemaTypes = enumArr.EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();

        Assert.Equal(14, schemaTypes.Length);
        Assert.Equal(EcosysMessageTypes.All.Count, schemaTypes.Length);
        foreach (string t in schemaTypes)
        {
            Assert.Contains(t, EcosysMessageTypes.All);
        }
    }

    [Fact]
    public void ProtocolMessagesSchema_ChunkHeaders_MatchChunkHeaderNames()
    {
        using JsonDocument doc = TestSchemaLoader.LoadJsonDocument("protocol_messages.schema.json");
        JsonElement requiredArr = doc.RootElement
            .GetProperty("$defs")
            .GetProperty("ChunkUploadHeaders")
            .GetProperty("required");

        string[] headers = requiredArr.EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();

        Assert.Contains(ChunkHeaderNames.Device, headers);
        Assert.Contains(ChunkHeaderNames.FileId, headers);
        Assert.Contains(ChunkHeaderNames.Offset, headers);
        Assert.Contains(ChunkHeaderNames.ChunkSha256, headers);
        Assert.Contains(ChunkHeaderNames.Signature, headers);
        Assert.Equal(5, headers.Length);
    }

    [Fact]
    public void EnvelopeFromJson_RejectsMissingRequiredFields()
    {
        const string missingCiphertext = """
            {"version":1,"msgId":"550e8400-e29b-41d4-a716-446655440000","senderDeviceId":"dev-1","timestampMs":100,"type":"ping","nonce":"AAECAwQFBgcICQoL"}
            """;

        Assert.ThrowsAny<JsonException>(() => EcosysEnvelope.FromJson(missingCiphertext));
    }
}
