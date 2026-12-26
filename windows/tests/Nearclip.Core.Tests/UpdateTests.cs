using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Updates of the edition from GitHub (PROTOCOL.md §17.2, DESIGN.md §12.3): what counts as a new version, what of a download is taken, and what becomes of the files.</summary>
public sealed class UpdateTests : IDisposable
{
    const string Zip = "Nearclip-Windows-x64.zip";
    const string Files = "https://github.com/ivLis-Studio/nearclip/releases/download/v1.10.1/";
    /// <summary>The version of everything that is built here, and of the file that stands in for the app.</summary>
    static readonly Version Built = AppRelease.ParseVersion(typeof(UpdateTests).Assembly.GetName().Version!.ToString(3))!;
    static readonly Version Before = new(Built.Major - 1, 0, 0);

    readonly string _app = Directory.CreateTempSubdirectory("nearclip-update-").FullName;
    readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string Key => Convert.ToBase64String(_signer.ExportSubjectPublicKeyInfo());

    public void Dispose()
    {
        _signer.Dispose();
        Directory.Delete(_app, recursive: true);
    }

    // ---- versions, and what GitHub says ----

    [Fact]
    public void Versions_AreComparedNumberByNumber()
    {
        var sorted = new[] { "1.0.0", "1.9.1", "1.9.10", "1.10.0", "1.10.1", "2.0.0", "10.0.0" }.Select(v => AppRelease.ParseVersion(v)!).ToList();
        Assert.Equal(sorted, sorted.OrderDescending().Order());
        Assert.Equal("1.10.0", sorted[3].ToString());
        Assert.Equal("https://github.com/ivLis-Studio/nearclip/releases/tag/v1.10.0", AppRelease.Page(sorted[3]).AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.10")]
    [InlineData("1.10.0.1")]
    [InlineData("v1.10.0")]
    [InlineData("1.10.0 ")]
    [InlineData("1..0")]
    [InlineData("1.-1.0")]
    [InlineData("1.+1.0")]
    [InlineData("1.10.0-beta")]
    [InlineData("1.1234567.0")]
    [InlineData("１.２.３")]
    public void OnlyThreeNumbers_AreAVersion(string text) => Assert.Null(AppRelease.ParseVersion(text));

    static Dictionary<string, object?> Asset(string name, long size) => new() { ["name"] = name, ["size"] = size, ["browser_download_url"] = Files + name };

    static AppRelease? Read(Action<Dictionary<string, object?>, Dictionary<string, object?>[]>? change = null, string file = Zip)
    {
        var assets = new[] { Asset("Nearclip-macOS.zip", 26_475_459), Asset(Zip, 106_755_879), Asset("SHA256SUMS.txt", 439), Asset("SHA256SUMS.txt.sig", 97) };
        var release = new Dictionary<string, object?> { ["tag_name"] = "v1.10.1", ["draft"] = false, ["prerelease"] = false, ["assets"] = assets };
        change?.Invoke(release, assets);
        return AppRelease.Read(JsonSerializer.SerializeToUtf8Bytes(release), file, AppRelease.Feed);
    }

    [Fact]
    public void AnAnswer_HasTheVersionAndItsFiles()
    {
        Assert.Equal(new AppRelease(new(1, 10, 1), new(Files + Zip), 106_755_879, new(Files + "SHA256SUMS.txt"), new(Files + "SHA256SUMS.txt.sig")), Read());
        Assert.Null(Read(file: "Nearclip-Windows-arm64.zip"));
        foreach (var text in new[] { "", "[]", "null", "{}", "<html>", "{\"tag_name\":\"v1.10.1\"}" }) Assert.Null(AppRelease.Read(Encoding.UTF8.GetBytes(text), Zip, AppRelease.Feed));
    }

    [Theory]
    [InlineData("draft", true)]
    [InlineData("prerelease", true)]
    [InlineData("tag_name", "1.10.1")]
    [InlineData("tag_name", "v1.10")]
    [InlineData("tag_name", "V1.10.1")]
    [InlineData("tag_name", 1)]
    [InlineData("tag_name", null)]
    [InlineData("assets", "none")]
    public void AnotherRelease_IsNone(string name, object? value) => Assert.Null(Read((release, _) => release[name] = value));

    [Theory]
    [InlineData("name", "other")]
    [InlineData("name", null)]
    [InlineData("size", 0)]
    [InlineData("size", -1)]
    [InlineData("size", 1L << 31)]
    [InlineData("size", "1")]
    [InlineData("browser_download_url", null)]
    [InlineData("browser_download_url", "releases/a.zip")]
    [InlineData("browser_download_url", "http://github.com/a.zip")]
    [InlineData("browser_download_url", "http://127.0.0.1/a.zip")]
    [InlineData("browser_download_url", "file:///C:/a.zip")]
    [InlineData("browser_download_url", "\\\\server\\a.zip")]
    public void EveryFile_HasToBeThere(string name, object? value)
    {
        for (var i = 1; i < 4; i++) Assert.Null(Read((_, assets) => assets[i][name] = value));
    }

    [Fact]
    public void AServerForTests_OnlyCountsForItself()
    {
        Uri here = new("http://127.0.0.1:8080/latest"), there = new("http://192.168.0.2/a");
        Assert.True(AppRelease.IsAllowed(here, here));
        Assert.True(AppRelease.IsAllowed(AppRelease.Feed, here));
        Assert.False(AppRelease.IsAllowed(here, AppRelease.Feed));
        Assert.False(AppRelease.IsAllowed(there, here));
        Assert.False(AppRelease.IsAllowed(there, there));
        Assert.False(AppRelease.IsAllowed(new("http://127.0.0.1.example.com/a"), here));
        Assert.False(AppRelease.IsAllowed(new("file:///a"), here));
    }

    // ---- the signature ----

    byte[] Signature(byte[] sums, ECDsa? signer = null) => Encoding.ASCII.GetBytes(
        Convert.ToBase64String((signer ?? _signer).SignData(sums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), Base64FormattingOptions.InsertLineBreaks) + "\n");

    [Fact]
    public void OnlyWhatIsSigned_Counts()
    {
        var digest = SHA256.HashData("the app"u8);
        string hex = Hex.Encode(digest), other = new('0', 64), good = $"{other}  Nearclip-Android.apk\n{hex}  {Zip}\n";
        bool IsGenuine(string sums, ECDsa? signer = null, string? signed = null) =>
            AppRelease.IsGenuine(digest, Zip, Encoding.UTF8.GetBytes(sums), Signature(Encoding.UTF8.GetBytes(signed ?? sums), signer), Key);

        Assert.True(IsGenuine(good));
        Assert.True(IsGenuine(good.Replace("\n", "\r\n")));
        Assert.True(IsGenuine($"{hex} *{Zip}"));
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(IsGenuine(good, stranger));
        Assert.False(IsGenuine(good, signed: good + " "));
        Assert.False(IsGenuine($"{other}  {Zip}\n")); // another file
        Assert.False(IsGenuine($"{hex}  Nearclip-Android.apk\n")); // the sum of another name
        Assert.False(IsGenuine($"{hex}  nearclip-windows-x64.zip\n"));
        Assert.False(IsGenuine($"{hex}  old/{Zip}\n"));
        Assert.False(IsGenuine($"{hex}  {Zip}\n{other}  {Zip}\n"));
        Assert.False(IsGenuine($"{hex}  {Zip}\n{hex}  {Zip}\n"));
        Assert.False(IsGenuine(""));
        foreach (var signature in new[] { "", "AAAA", "no base64", "<html>" })
            Assert.False(AppRelease.IsGenuine(digest, Zip, Encoding.UTF8.GetBytes(good), Encoding.UTF8.GetBytes(signature), Key));
        // The real key can be read, and is another one.
        Assert.False(AppRelease.IsGenuine(digest, Zip, Encoding.UTF8.GetBytes(good), Signature(Encoding.UTF8.GetBytes(good))));
        using var real = ECDsa.Create();
        real.ImportSubjectPublicKeyInfo(Convert.FromBase64String(AppRelease.Key), out _);
        Assert.Equal(256, real.KeySize);
    }

    /// <summary>Made by "openssl dgst -sha256 -sign key.pem | openssl base64", as the workflow for releases does.</summary>
    [Fact]
    public void ASignatureOfOpenSsl_IsRead()
    {
        const string key = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEh9MRUARSf+4fbfNE+9Kcng1ejEPr8i5QcvBMIe1SBxV6kX8O+I4rf36hvTmin/vr8CVO1z/79SiSF1lDLrgWjw==";
        const string signature = "MEQCIBPhkui9eFC62uFis/QDhMWOn3DQn0Hzx5q2h7tF//xMAiBehHlpTqMW/f1F\nA8FCOLRYJ+rVwdoJ4ysQTM5CuBZ9FA==\n";
        var digest = SHA256.HashData("the app"u8);
        var sums = Encoding.UTF8.GetBytes($"{Hex.Encode(digest)}  {Zip}\n");
        Assert.True(AppRelease.IsGenuine(digest, Zip, sums, Encoding.ASCII.GetBytes(signature), key));
        sums[0] ^= 1;
        Assert.False(AppRelease.IsGenuine(digest, Zip, sums, Encoding.ASCII.GetBytes(signature), key));
    }

    // ---- what is in the ZIP ----

    static byte[] Zipped(params (string Name, string Text)[] files) => Zipped(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text))));

    static byte[] Zipped(IEnumerable<(string Name, byte[] Data)> files, int attributes = 0)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in files)
            {
                var entry = archive.CreateEntry(name);
                entry.ExternalAttributes = attributes;
                using var stream = entry.Open();
                stream.Write(data);
            }
        return zip.ToArray();
    }

    /// <summary>The files below a folder and what is in them, sorted.</summary>
    /// <param name="without">But not those whose path begins like this.</param>
    static string Tree(string folder, params string[] without) => string.Join(' ', Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).Where(file => !without.Any(file.StartsWith)).Order(StringComparer.Ordinal)
        .Select(file => file + "=" + File.ReadAllText(Path.Combine(folder, file))));

    string Unpacked(byte[] zip)
    {
        var folder = Path.Combine(_app, Guid.NewGuid().ToString("N"));
        UpdateFolder.Unpack(new MemoryStream(zip), folder);
        return Tree(folder);
    }

    [Fact]
    public void AZip_IsUnpacked_WithEitherKindOfSlash()
    {
        Assert.Equal("Assets/a.png=1 Nearclip.exe=2 af-ZA/Microsoft.ui.xaml.dll.mui=3 한글.txt=4",
            Unpacked(Zipped(("Assets/", ""), ("Assets/a.png", "1"), ("Nearclip.exe", "2"), ("af-ZA\\Microsoft.ui.xaml.dll.mui", "3"), ("한글.txt", "4"))));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a/..")]
    [InlineData("./evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("\\evil.txt")]
    [InlineData("//evil.txt")]
    [InlineData("a//evil.txt")]
    [InlineData("C:\\evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:evil.txt")]
    [InlineData("\\\\server\\share\\evil.txt")]
    [InlineData("\\\\?\\C:\\evil.txt")]
    [InlineData("a.txt:evil")]
    [InlineData("NUL")]
    [InlineData("a/con.txt")]
    [InlineData("evil.txt.")]
    [InlineData("evil.txt ")]
    [InlineData(".. /evil.txt")]
    [InlineData("a\u0000b")]
    [InlineData("/")]
    [InlineData("../")]
    public void NoPath_LeavesTheFolder(string name)
    {
        Assert.Throws<InvalidDataException>(() => Unpacked(Zipped(("good.txt", "1"), (name, "2"))));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_app)); // not even the good one
    }

    [Theory]
    [InlineData("Nearclip.exe", "nearclip.EXE")]
    [InlineData("Assets/a.png", "assets\\A.png")]
    [InlineData("a", "a")]
    public void NamesThatWindowsTakesForTheSame_AreNotTaken(string one, string other) =>
        Assert.Throws<InvalidDataException>(() => Unpacked(Zipped((one, "1"), (other, "2"))));

    [Theory]
    [InlineData(0xA1FFu << 16, false)] // a link
    [InlineData(0x21FFu << 16, false)] // a device
    [InlineData(0x400u, false)] // a link of Windows
    [InlineData(0x81A4u << 16, true)]
    [InlineData(0x20u, true)]
    public void OnlyFiles_AreTaken(uint attributes, bool isFile)
    {
        var zip = Zipped([("a", "/etc/hosts"u8.ToArray())], unchecked((int)attributes));
        if (isFile) Assert.Equal("a=/etc/hosts", Unpacked(zip));
        else Assert.Throws<InvalidDataException>(() => Unpacked(zip));
    }

    [Fact]
    public void WhatClaimsToBeTooMuch_IsNotUnpacked()
    {
        var zip = Zipped(("a", "1"), ("b", "2"));
        // The size of the last file as the directory at the end of the ZIP has it.
        BitConverter.TryWriteBytes(zip.AsSpan(zip.AsSpan().LastIndexOf("PK\u0001\u0002"u8) + 24), 0x7000_0000);
        Assert.Throws<InvalidDataException>(() => Unpacked(zip));
        Assert.Throws<InvalidDataException>(() => Unpacked(Zipped(Enumerable.Range(0, 5001).Select(i => ("f" + i, Array.Empty<byte>())))));
        Assert.Throws<InvalidDataException>(() => Unpacked("no zip"u8.ToArray()));
    }

    /// <summary>An app in a ZIP, with a file that says its version.</summary>
    static byte[] App(params (string Name, string Text)[] files) =>
        Zipped(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text))).Append(("Nearclip.dll", File.ReadAllBytes(typeof(UpdateTests).Assembly.Location))));

    /// <summary>Downloads this ZIP, so to speak, and unpacks it.</summary>
    UpdateFolder Update(byte[] zip, Version? says = null, Version? running = null, byte[]? signed = null)
    {
        var update = new UpdateFolder(_app);
        Assert.True(update.Make());
        Assert.True(update.HasRoomFor(zip.Length));
        File.WriteAllBytes(update.Zip, zip);
        var sums = Encoding.UTF8.GetBytes($"{Hex.Encode(SHA256.HashData(signed ?? zip))}  {Zip}\n");
        Uri nowhere = new("https://example.com/");
        update.Unpack(new(says ?? Built, nowhere, zip.Length, nowhere, nowhere), Zip, sums, Signature(sums), running ?? Before, Key);
        return update;
    }

    [Fact]
    public void ADownload_IsTheVersionThatWasSaid()
    {
        var zip = App(("Nearclip.exe", "new"));
        var update = Update(zip);
        Assert.Equal("new", File.ReadAllText(Path.Combine(update.Helper, "Nearclip.exe")));
        Assert.True(update.Delete());
        Assert.True(update.Delete());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_app));

        Assert.Throws<InvalidDataException>(() => Update(zip, says: new(99, 0, 0))); // an old one that is signed, passed off as a new one
        Assert.Throws<InvalidDataException>(() => Update(zip, running: Built));
        Assert.Throws<InvalidDataException>(() => Update(zip, signed: App(("Nearclip.exe", "other"))));
        Assert.Throws<InvalidDataException>(() => Update(App(("Other.exe", "new"))));
        Assert.Throws<InvalidDataException>(() => Update(Zipped(("Nearclip.exe", "new"), ("Nearclip.dll", "no app"))));
        Assert.Throws<InvalidDataException>(() => Update(Zipped(("Nearclip.exe", "new"))));
    }

    // ---- the files of the app ----

    /// <summary>Writes the files of the app that is there, and the list that its build made.</summary>
    void Install(params (string Name, string Text)[] files)
    {
        Put(files);
        Put(("Nearclip.files.txt", string.Join("\r\n", files.Select(f => f.Name).Append("Nearclip.files.txt")) + "\r\n"));
    }

    void Put(params (string Name, string Text)[] files)
    {
        foreach (var (name, text) in files)
        {
            var path = Path.Combine([_app, .. name.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }

    /// <summary>What is there of the app and of the user.</summary>
    string Installed() => Tree(_app, "Nearclip.update/", "Nearclip.dll");

    static readonly (string, string)[] New = [("Nearclip.exe", "new"), ("Assets/a.png", "new"), ("ko/fresh.dll", "new"), ("Nearclip.files.txt", "list")];

    [Fact]
    public void TheNewFiles_TakeThePlaceOfTheOldOnes_AndThoseOfTheUserStay()
    {
        Install(("Nearclip.exe", "old"), ("Assets\\a.png", "old"), ("Assets\\gone.png", "old"), ("deleted.txt", "old"));
        File.Delete(Path.Combine(_app, "deleted.txt"));
        Put(("mine.txt", "mine"), ("Assets\\mine.png", "mine"));
        var before = Installed();
        var update = Update(App(New));
        Assert.Equal(before, Installed());

        // By the process that runs from there.
        var helper = UpdateFolder.Around(update.Helper + Path.DirectorySeparatorChar)!;
        Assert.Equal(_app, helper.App);
        helper.Replace();
        Assert.Equal("Assets/a.png=new Assets/mine.png=mine Nearclip.exe=new Nearclip.files.txt=list ko/fresh.dll=new mine.txt=mine", Installed());
        // The new version does not start.
        Assert.True(helper.PutBack());
        Assert.Equal(before, Installed());
        Assert.True(update.Delete());
        Assert.Equal(before, Installed());
    }

    [Fact]
    public void WhenSomethingFails_EverythingIsAsItWas()
    {
        Install(("Nearclip.exe", "old"), ("Assets\\a.png", "old"));
        // It is not in the list, so it is not from Nearclip, and stays.
        Put(("ko\\fresh.dll", "mine"));
        var before = Installed();
        var update = Update(App(New));
        Assert.ThrowsAny<IOException>(update.Replace);
        Assert.Equal(before, Installed());
        // The same once more, when that is out of the way.
        File.Delete(Path.Combine(_app, "ko", "fresh.dll"));
        update.Replace();
        Assert.Equal("Assets/a.png=new Nearclip.exe=new Nearclip.files.txt=list ko/fresh.dll=new", Installed());
    }

    [Fact]
    public void AListThatLeadsElsewhere_IsNotFollowed()
    {
        var outside = Path.GetFileName(_app) + ".txt";
        Install(("Nearclip.exe", "old"), ($"..\\{outside}", "mine"));
        try
        {
            var update = Update(App(New));
            Assert.Throws<InvalidDataException>(update.Replace);
            Assert.Equal("mine", File.ReadAllText(_app + ".txt"));
            Assert.StartsWith("Nearclip.exe=old", Installed());
        }
        finally { File.Delete(_app + ".txt"); }
    }

    [Fact]
    public void WithoutTheList_WhatComesAgainIsReplaced()
    {
        Put(("Nearclip.exe", "old"), ("Assets\\a.png", "old"), ("Assets\\gone.png", "old"), ("mine.txt", "mine"));
        Update(App(New)).Replace();
        Assert.Equal("Assets/a.png=new Assets/gone.png=old Nearclip.exe=new Nearclip.files.txt=list ko/fresh.dll=new mine.txt=mine", Installed());
    }

    [Fact]
    public void TheHelper_OnlyWorksWhereItBelongs()
    {
        Assert.Null(UpdateFolder.Around(_app));
        Assert.Null(UpdateFolder.Around(Path.Combine(_app, "helper")));
        Assert.Null(UpdateFolder.Around(Path.Combine(_app, "Nearclip.update", "new")));
    }

    [Fact]
    public void AFolderThatCannotBeWrittenTo_SaysSo()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Windows has other rights (tools/acceptance/windows_ci.py), and nothing keeps root out.");
            return;
        }
        File.SetUnixFileMode(_app, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Assert.False(new UpdateFolder(_app).Make()); }
        finally { File.SetUnixFileMode(_app, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.True(new UpdateFolder(_app).Make());
    }

    // ---- the way from the server ----

    /// <summary>A web server on this PC that says what the test wants it to.</summary>
    sealed class WebServer : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public List<string> Requests { get; } = [];
        /// <summary>What it writes when somebody asks for a path.</summary>
        public Dictionary<string, Func<Stream, Task>> Answers { get; } = [];

        public WebServer()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        public Uri this[string path] => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{path}");

        public void Says(string path, string head, string body = "", Func<Task>? then = null) => Answers[path] = async stream =>
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {head}\r\nConnection: close\r\n\r\n{body}"));
            if (then is not null) await then();
        };

        async Task ServeAsync()
        {
            try
            {
                while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is ObjectDisposedException or SocketException) { }
        }

        async Task AnswerAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var (head, bytes) = ("", new byte[4096]);
                while (!head.Contains("\r\n\r\n")) head += Encoding.ASCII.GetString(bytes, 0, await stream.ReadAsync(bytes));
                lock (Requests) Requests.Add(head);
                await Answers[head.Split(' ')[1][1..]](stream);
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    sealed class Counter : IProgress<long>
    {
        public long Last;
        public void Report(long value) => Last = value;
    }

    [Fact]
    public async Task FilesComeFromAnotherServer_WithoutAWordAboutThisPc()
    {
        var cancel = TestContext.Current.CancellationToken;
        using WebServer github = new(), files = new();
        github.Says("latest", "200 OK", $$"""
            {"tag_name":"v9.9.9","assets":[{"name":"a.zip","size":7,"browser_download_url":"{{github["a.zip"]}}"},
            {"name":"SHA256SUMS.txt","size":4,"browser_download_url":"{{github["sums"]}}"},{"name":"SHA256SUMS.txt.sig","size":4,"browser_download_url":"{{github["sums"]}}"}]}
            """);
        github.Says("a.zip", $"302 Found\r\nLocation: {files["real"]}");
        github.Says("sums", "307 Temporary Redirect\r\nLocation: /moved");
        github.Says("moved", "200 OK\r\nContent-Length: 4", "sums");
        files.Says("real", "200 OK\r\nContent-Length: 7", "the app");
        var server = new ReleaseServer(github["latest"]);
        var release = await server.NewestAsync("a.zip", cancel);
        Assert.Equal(new Version(9, 9, 9), release!.Version);
        Assert.Null(await server.NewestAsync("b.zip", cancel));
        Assert.Equal("sums", Encoding.UTF8.GetString(await server.ReadAsync(release.Sums, cancel)));
        var (path, progress) = (Path.Combine(_app, "a.zip"), new Counter());
        await server.DownloadAsync(release, path, progress, cancel);
        Assert.Equal("the app", File.ReadAllText(path));
        Assert.Equal(7, progress.Last);
        Assert.All([.. github.Requests, .. files.Requests], request =>
            Assert.Equal(["Host", "User-Agent"], request.Split("\r\n").Skip(1).Where(line => line.Length > 0).Select(line => line.Split(':')[0]).Order()));
        Assert.Contains("User-Agent: Nearclip\r\n", files.Requests[0]);
    }

    [Fact]
    public async Task ADownloadThatGoesWrong_Ends()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var web = new WebServer();
        var server = new ReleaseServer(web["latest"]) { Patience = TimeSpan.FromMilliseconds(400) };
        var count = 0;
        Task Download(string path, long size = 7, CancellationToken? stop = null) =>
            server.DownloadAsync(new(new(9, 9, 9), web[path], size, web["sums"], web["sums"]), Path.Combine(_app, "file" + count++), new Counter(), stop ?? cancel);

        web.Says("cut", "200 OK\r\nContent-Length: 7", "the");
        await Assert.ThrowsAnyAsync<IOException>(() => Download("cut"));
        web.Says("short", "200 OK", "the");
        await Assert.ThrowsAnyAsync<IOException>(() => Download("short"));
        web.Says("long", "200 OK", "the app and more");
        await Assert.ThrowsAsync<InvalidDataException>(() => Download("long"));
        web.Says("gone", "404 Not Found");
        await Assert.ThrowsAsync<HttpRequestException>(() => Download("gone"));
        web.Says("round", "302 Found\r\nLocation: /round");
        await Assert.ThrowsAsync<HttpRequestException>(() => Download("round"));
        foreach (var elsewhere in new[] { "http://192.0.2.1/a", "file:///etc/hosts", "ftp://127.0.0.1/a" })
        {
            web.Says("away", "302 Found\r\nLocation: " + elsewhere);
            await Assert.ThrowsAsync<InvalidDataException>(() => Download("away"));
        }
        // Nothing comes any more. A slow server is fine as long as it goes on.
        var never = new TaskCompletionSource();
        web.Says("stands", "200 OK\r\nContent-Length: 7", "the", () => never.Task);
        var stands = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download("stands"));
        Assert.False(cancel.IsCancellationRequested, stands.Message);
        web.Answers["slow"] = async stream =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\n"u8.ToArray());
            foreach (var letter in "the app"u8.ToArray())
            {
                await Task.Delay(100);
                await stream.WriteAsync(new[] { letter });
            }
        };
        await Download("slow");
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download("stands", stop: stop.Token));
        Assert.True(stop.IsCancellationRequested);
        never.SetResult();
    }

    [Fact]
    public async Task AnotherServerThanThisPc_NeedsHttps()
    {
        var server = new ReleaseServer(new("http://192.0.2.1/latest"));
        await Assert.ThrowsAsync<InvalidDataException>(() => server.NewestAsync("a.zip", TestContext.Current.CancellationToken));
    }
}
