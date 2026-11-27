using System.Text.Json.Serialization;
using Ecosys.Core.Otp;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class OtpVectorsTests
{
    private sealed record OtpVectorCase(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("sender")] string Sender,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("body")] string Body,
        [property: JsonPropertyName("expectedCode")] string? ExpectedCode);

    public static TheoryData<string, string, string, string, string?> GetOtpVectors()
    {
        List<OtpVectorCase> cases = TestVectorLoader.LoadJson<List<OtpVectorCase>>("otp_vectors.json");
        var data = new TheoryData<string, string, string, string, string?>();
        foreach (OtpVectorCase c in cases)
        {
            data.Add(c.Id, c.Sender, c.Title, c.Body, c.ExpectedCode);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(GetOtpVectors))]
    public void Extract_MatchesAllCanonicalOtpVectors(
        string id,
        string sender,
        string title,
        string body,
        string? expectedCode)
    {
        OtpExtractionResult? result = OtpExtractor.Extract(sender, title, body);
        Assert.True(
            string.Equals(expectedCode, result?.Code, StringComparison.Ordinal),
            $"Vector '{id}' expected '{expectedCode ?? "<null>"}' but got '{result?.Code ?? "<null>"}'.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n  ")]
    public void ExtractCode_HandlesNullAndWhitespace(string? body)
    {
        Assert.Null(OtpExtractor.ExtractCode(body));
    }
}
