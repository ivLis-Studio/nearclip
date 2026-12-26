using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>The search in the settings (DESIGN.md §12.2).</summary>
public sealed class SettingsSearchTests
{
    sealed record Setting(string Name, string Detail, string Words, string Page);

    static readonly Setting[] Settings =
    [
        new("블루투스로 가까이 있는 기기 찾기", "같은 네트워크가 없어도 글자와 코드를 보내요.", "bluetooth offline 근처", "기기"),
        new("연결 확인", "기기가 연결되지 않으면 이유를 찾아줘요.", "problem offline 진단", "기기"),
        new("사진에서 위치 지우기", "복사한 사진을 촬영한 곳 없이 보내요.", "gps exif", "주고받기"),
        new("보관함 정리", "", "folder", "보관"),
        new("앱 잠금", "Windows Hello로 잠가요.", "pin fingerprint 지문", "개인정보 보호"),
        new("잠그기까지 걸리는 시간", "", "", "개인정보 보호"),
        new("테마", "", "dark light 다크 모드", "일반"),
    ];

    static string Find(string text) => string.Join(" | ", SettingsSearch.Find(text, Settings, s => s.Name, s => [s.Detail, s.Words, s.Page]).Select(s => s.Name.Split(' ')[0]));

    [Theory]
    // By its name, which counts more than what is said about another one.
    [InlineData("블루투스", "블루투스로")]
    [InlineData("연결", "연결")]
    [InlineData("사진", "사진에서")]
    [InlineData("기기", "블루투스로 | 연결")]
    [InlineData("보관", "보관함")]
    // First consonants, and a syllable that is not finished.
    [InlineData("ㅂㄹㅌㅅ", "블루투스로")]
    [InlineData("ㅇㅈㄱ", "")]
    [InlineData("ㅇㄱ ㅎㅇ", "연결")]
    [InlineData("블룹", "")]
    [InlineData("블루ㅌ", "블루투스로")]
    [InlineData("테ㅁ", "테마")]
    [InlineData("잠ㄱ", "앱 | 잠그기까지")]
    // Other words for it, in any language and with several of them.
    [InlineData("OFFLINE", "블루투스로 | 연결")]
    [InlineData("offline 진단", "연결")]
    [InlineData("hello 지문", "앱")]
    [InlineData("다크", "테마")]
    [InlineData("일반", "테마")]
    [InlineData("offline exif", "")]
    [InlineData("프린터", "")]
    [InlineData("  ", "")]
    public void Settings_AreFound(string text, string expected) => Assert.Equal(expected, Find(text));

    [Fact]
    public void Names_ComeFirst()
    {
        Setting[] settings =
        [
            new("Card size", "", "history", "History window"), new("Clear history", "", "", "Storage"), new("Backup", "Keeps history in one file.", "", "Storage"),
            new("Show history", "", "", "Shortcuts"),
        ];
        Assert.Equal(["Clear history", "Show history", "Card size", "Backup"], SettingsSearch.Find("history", settings, s => s.Name, s => [s.Detail, s.Words, s.Page]).Select(s => s.Name));
    }
}
