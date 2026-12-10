using System.Text.Json;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Every case of spec/sensitive-vectors.json (PROTOCOL.md §12.6).</summary>
public sealed class SensitiveTests
{
    public static TheoryData<string, string, string?> Vectors()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sensitive-vectors.json")));
        var data = new TheoryData<string, string, string?>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var kind = c.GetProperty("kind");
            data.Add(c.GetProperty("name").GetString()!, c.GetProperty("text").GetString()!, kind.ValueKind == JsonValueKind.Null ? null : kind.GetString());
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Detector_MatchesTheReference(string name, string text, string? kind)
    {
        var found = SensitiveText.Detect(text);
        Assert.True(found == kind, $"{name}: expected {kind ?? "none"}, got {found ?? "none"}");
    }

    [Fact]
    public void Vectors_AreAllThere() => Assert.True(Vectors().Count >= 70);
}
