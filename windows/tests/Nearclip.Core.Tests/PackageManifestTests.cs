using System.Xml.Linq;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>What the Microsoft Store edition declares (packaging\Package.appxmanifest). MakeAppx knows the whole schema, but only when a
/// package is built on Windows, and it does not miss a text.</summary>
public sealed class PackageManifestTests
{
    static readonly XNamespace Uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
    static readonly XDocument Manifest = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Package.appxmanifest"));

    static XElement Extension(string category) =>
        Assert.Single(Manifest.Descendants(), e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == category);

    [Fact]
    public void TheShareSheet_OffersNearclip_ForEverythingItSends()
    {
        var parts = Assert.Single(Extension("windows.shareTarget").Elements()).Elements().ToList();
        // The schema wants the file types before the formats.
        Assert.Equal(Uap + "SupportsAnyFileType", Assert.Single(parts[0].Elements()).Name);
        Assert.All(parts.Skip(1), p => Assert.Equal(Uap + "DataFormat", p.Name));
        Assert.Equal(["StorageItems", "Text", "WebLink", "Uri", "Bitmap"], parts.Skip(1).Select(p => p.Value));
    }

    [Fact]
    public void ABackup_StartsNearclip_WithItsPath()
    {
        var type = Assert.Single(Extension("windows.fileTypeAssociation").Elements());
        Assert.Equal("FileTypeAssociation", type.Name.LocalName);
        Assert.Equal("\"%1\"", (string?)type.Attribute("Parameters"));
        Assert.Matches("^[a-z-]{1,100}$", (string?)type.Attribute("Name"));
        Assert.Equal(".nearclip", Assert.Single(type.Descendants(Uap + "FileType")).Value);
        Assert.Equal("ms-resource:BackupFile", type.Element(Uap + "DisplayName")?.Value);
    }

    [Fact]
    public void NewExtensions_StartTheApp()
    {
        foreach (var category in new[] { "windows.startupTask", "windows.protocol", "windows.fileTypeAssociation", "windows.shareTarget" })
            Assert.Equal(("Nearclip.exe", "Windows.FullTrustApplication"), ((string?)Extension(category).Attribute("Executable"), (string?)Extension(category).Attribute("EntryPoint")));
    }

    [Fact]
    public void Bluetooth_IsDeclared()
    {
        var capabilities = Assert.Single(Manifest.Descendants(), e => e.Name.LocalName == "Capabilities").Elements().Select(e => (Kind: e.Name.LocalName, Name: (string?)e.Attribute("Name"))).ToList();
        Assert.Contains(("DeviceCapability", "bluetooth"), capabilities);
        // The schema wants those of devices after all others.
        Assert.Equal(capabilities.OrderBy(c => c.Kind == "DeviceCapability"), capabilities);
    }

    [Fact]
    public void Texts_AreThereInEveryLanguage()
    {
        const string prefix = "ms-resource:";
        var names = Manifest.DescendantNodes().OfType<XText>().Select(t => t.Value).Concat(Manifest.Descendants().Attributes().Select(a => a.Value))
            .Where(v => v.StartsWith(prefix, StringComparison.Ordinal)).Select(v => v[prefix.Length..]).ToList();
        var languages = Manifest.Descendants().Where(e => e.Name.LocalName == "Resource").Select(e => (string)e.Attribute("Language")!).ToList();
        Assert.NotEmpty(names);
        Assert.Equal(7, languages.Count);
        foreach (var language in languages)
        {
            var texts = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Strings", language, "Resources.resw")).Descendants("data")
                .ToDictionary(d => (string)d.Attribute("name")!, d => d.Element("value")!.Value);
            Assert.All(names, name => Assert.NotEmpty(texts[name]));
        }
    }
}
