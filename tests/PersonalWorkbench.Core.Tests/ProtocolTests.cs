using System.Text.Json.Nodes;
using PersonalWorkbench.Core.Sync;

namespace PersonalWorkbench.Core.Tests;

public class ProtocolTests
{
    [Fact]
    public void CanonicalJson_matches_the_JavaScript_reference_output()
    {
        // Fixtures/canonical-json-vectors.json 是用 macOS 仓库 server/src/protocol.ts 的 canonicalJson
        // 实际跑出来的结果；两边的输出必须逐字节一致，否则冲突时 Mac 和 Windows 可能选出不同的胜者。
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "canonical-json-vectors.json")))!;
        var inputs = fixture["inputs"]!.AsArray();
        var expected = fixture["out"]!.AsArray();

        Assert.Equal(expected.Count, inputs.Count);
        for (var i = 0; i < inputs.Count; i++)
        {
            Assert.Equal(expected[i]!.GetValue<string>(), Protocol.CanonicalJson(inputs[i]));
        }
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(-5, "-5")]
    [InlineData(1.5, "1.5")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(1.25e-6, "0.00000125")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(123.456, "123.456")]
    [InlineData(5e-324, "5e-324")]
    public void JsNumber_follows_ECMAScript_Number_toString(double value, string expected) =>
        Assert.Equal(expected, Protocol.JsNumber(value));

    private static SyncRecord Record(string updatedAt, string? deletedAt = null, string note = "") =>
        new("checkin", "c1", updatedAt, deletedAt, new JsonObject { ["id"] = "c1", ["note"] = note });

    [Fact]
    public void Newer_updatedAt_wins_and_a_delete_is_just_another_write()
    {
        var edit = Record("2026-10-01T10:00:00.000Z");
        var laterDelete = Record("2026-10-01T11:00:00.000Z", "2026-10-01T11:00:00.000Z");
        var earlierDelete = Record("2026-10-01T09:00:00.000Z", "2026-10-01T09:00:00.000Z");

        Assert.True(Protocol.IsNewer(laterDelete, edit));
        Assert.True(Protocol.IsNewer(edit, earlierDelete));
        Assert.False(Protocol.IsNewer(edit, edit));
    }

    [Fact]
    public void Ties_pick_one_winner_regardless_of_comparison_order()
    {
        var a = Record("2026-10-01T10:00:00.000Z", note: "a");
        var b = Record("2026-10-01T10:00:00.000Z", note: "b");
        Assert.NotEqual(0, Protocol.Compare(a, b));
        Assert.Equal(-Protocol.Compare(a, b), Protocol.Compare(b, a));
    }

    [Fact]
    public void Parse_accepts_a_valid_record_and_keeps_its_data()
    {
        var parsed = Protocol.Parse(Protocol.ToJson(Record("2026-10-01T10:00:00.000Z")));
        Assert.NotNull(parsed);
        Assert.Equal("c1", parsed.Id);
        Assert.Equal("", parsed.Data["note"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""null""")]
    [InlineData("""[]""")]
    [InlineData("""{"kind":"setting","id":"c1","updatedAt":"2026-10-01T10:00:00.000Z","deletedAt":null,"data":{"id":"c1"}}""")]
    [InlineData("""{"kind":"checkin","id":"","updatedAt":"2026-10-01T10:00:00.000Z","deletedAt":null,"data":{"id":""}}""")]
    [InlineData("""{"kind":"checkin","id":"c1","updatedAt":"2026-10-01 10:00","deletedAt":null,"data":{"id":"c1"}}""")]
    [InlineData("""{"kind":"checkin","id":"c1","updatedAt":"2026-10-01T10:00:00.000Z","deletedAt":"yesterday","data":{"id":"c1"}}""")]
    [InlineData("""{"kind":"checkin","id":"c1","updatedAt":"2026-10-01T10:00:00.000Z","deletedAt":null,"data":[]}""")]
    [InlineData("""{"kind":"checkin","id":"c1","updatedAt":"2026-10-01T10:00:00.000Z","deletedAt":null,"data":{"id":"other"}}""")]
    public void Parse_rejects_invalid_records(string json) => Assert.Null(Protocol.Parse(JsonNode.Parse(json)));

    [Fact]
    public void Parse_rejects_oversized_records()
    {
        var big = Record("2026-10-01T10:00:00.000Z", note: new string('x', 70 * 1024));
        Assert.Null(Protocol.Parse(Protocol.ToJson(big)));
    }

    [Theory]
    [InlineData(" https://1.2.3.4:8443/ ", "https://1.2.3.4:8443")]
    public void Server_url_is_normalized(string input, string expected) =>
        Assert.Equal(expected, SyncConfigRules.NormalizeServerUrl(input));

    [Theory]
    [InlineData("http://1.2.3.4:8443")]
    [InlineData("https://1.2.3.4:8443/api")]
    [InlineData("not a url")]
    public void Server_url_must_be_bare_https(string input) =>
        Assert.Throws<SyncException>(() => SyncConfigRules.NormalizeServerUrl(input));
}
