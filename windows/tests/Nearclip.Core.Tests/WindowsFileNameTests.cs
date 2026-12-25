using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Names of received files on Windows (DESIGN.md §9.13, PROTOCOL.md §12.7). The rules are the same on every system.</summary>
public sealed class WindowsFileNameTests
{
    [Theory]
    [InlineData("Report.pdf", "Report.pdf")]
    [InlineData("한글 파일 😀 (2).txt", "한글 파일 😀 (2).txt")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData("a.txt:b", "a.txt_b")]
    [InlineData("a.txt::$DATA", "a.txt__$DATA")]
    [InlineData("what? <really> \"yes\" | no*.txt", "what_ _really_ _yes_ _ no_.txt")]
    [InlineData("a/b\\c.txt", "a_b_c.txt")]
    [InlineData("a\tb\u0001\u0085.txt", "a_b__.txt")]
    [InlineData("name.", "name")]
    [InlineData("name.txt. . ", "name.txt")]
    [InlineData("wait...txt", "wait...txt")]
    [InlineData("", "File")]
    [InlineData(" . . ", "File")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("Nul.tar.gz", "_Nul.tar.gz")]
    [InlineData("aux. ", "_aux")]
    [InlineData("COM1 .log", "_COM1 .log")]
    [InlineData("LPT9.", "_LPT9")]
    [InlineData("com³.txt", "_com³.txt")]
    [InlineData("CONOUT$", "_CONOUT$")]
    [InlineData("CONSOLE.txt", "CONSOLE.txt")]
    [InlineData("COM10.txt", "COM10.txt")]
    [InlineData("my.con", "my.con")]
    public void Names_BecomeOnesThatWindowsTakes(string name, string expected)
    {
        Assert.Equal(expected, WindowsFileName.Clean(name));
        Assert.Equal(expected, WindowsFileName.Clean(expected));
        Assert.Equal(Path.Combine("folder", expected), WindowsFileName.PathIn("folder", name));
    }

    [Fact]
    public void HalfOfACharacter_IsReplaced()
    {
        Assert.Equal("x_.txt", WindowsFileName.Clean("x\ud83d.txt"));
        Assert.Equal("_x.txt", WindowsFileName.Clean("\ude00x.txt"));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(150)]
    [InlineData(200)]
    public void LongNames_AreShortened_AndKeepTheirExtension(int depth)
    {
        var folder = Path.DirectorySeparatorChar + new string('d', depth - 1);
        foreach (var stem in new[] { new string('n', 300), string.Concat(Enumerable.Repeat("긴 이름 ", 60)), string.Concat(Enumerable.Repeat("😀", 150)), "x" + string.Concat(Enumerable.Repeat("😀", 150)) })
        {
            var path = WindowsFileName.PathIn(folder, stem + ".docx");
            var name = Path.GetFileName(path);
            Assert.InRange(path.Length, 250, 259);
            Assert.InRange(name.Length, 1, 255);
            Assert.StartsWith(Path.GetFileNameWithoutExtension(name), stem);
            Assert.EndsWith(".docx", name);
            Assert.DoesNotContain('\ufffd', System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(name)));
        }
        // A sentence is no extension, and nothing that was cut ends in a dot or a space.
        var sentence = "Notes. " + string.Join(' ', Enumerable.Repeat("What came up in the meeting", 20));
        Assert.StartsWith("Notes. What came up", Path.GetFileName(WindowsFileName.PathIn(folder, sentence)));
        Assert.All(Enumerable.Range(0, 40), i => Assert.DoesNotMatch(@"[. ]\z", WindowsFileName.PathIn(folder, new string('n', i) + string.Concat(Enumerable.Repeat(". ", 200)) + "end")));
        // What is left after the cut is no device either.
        Assert.Equal("_CON.txt", Path.GetFileName(WindowsFileName.PathIn(folder, "CON" + new string(' ', 300) + "x.txt")));
    }

    [Fact]
    public void AVeryDeepFolder_StillGetsReadableNames()
    {
        var path = WindowsFileName.PathIn(Path.DirectorySeparatorChar + new string('d', 300), "Quarterly report of the whole company.pdf");
        Assert.Equal("Quarterly report of the who.pdf", Path.GetFileName(path));
    }

    [Fact]
    public void ANameThatIsTaken_GetsANumber_WithinTheSameLimits()
    {
        var folder = Directory.CreateTempSubdirectory("nearclip-names-").FullName;
        try
        {
            string Take(string name)
            {
                var path = WindowsFileName.FreePath(folder, name);
                File.WriteAllText(path, "");
                return Path.GetFileName(path);
            }
            Assert.Equal(["Report.pdf", "Report (2).pdf"], [Take("Report.pdf"), Take("Report.pdf")]);
            Directory.CreateDirectory(Path.Combine(folder, "Report (3).pdf"));
            Assert.Equal("Report (4).pdf", Take("Report.pdf"));
            Assert.Equal([".gitignore", ".gitignore (2)"], [Take(".gitignore"), Take(".gitignore")]);
            Assert.Equal(["_NUL.tar.gz", "_NUL.tar (2).gz"], [Take("NUL.tar.gz"), Take("NUL.tar.gz")]);
            Assert.Equal(["a_b", "a_b (2)"], [Take("a:b"), Take("a?b")]);
            var (first, second) = (Take(new string('n', 300) + ".txt"), Take(new string('n', 300) + ".txt"));
            Assert.Equal(first.Length, second.Length);
            Assert.EndsWith("n (2).txt", second);
            Assert.True(Path.Combine(folder, second).Length <= 259);
        }
        finally { Directory.Delete(folder, true); }
    }
}
