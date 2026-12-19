using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace Shazim.Tests;

/// <summary>Checks the Settings page source: every section must say which category it belongs to.</summary>
public class SettingsLayoutTests
{
    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "Shazim", "App");
            if (Directory.Exists(app)) return app;
        }
        throw new DirectoryNotFoundException("src/Shazim/App not found above the test folder");
    }

    [Fact]
    public void EverySectionHasAKnownCategory()
    {
        var app = AppDir();
        using var fr = JsonDocument.Parse(File.ReadAllText(Path.Combine(app, "Strings", "fr.json")));
        var known = fr.RootElement.EnumerateObject().Select(p => p.Name)
            .Where(n => n.StartsWith("settings.cat_")).Select(n => n["settings.cat_".Length..]).ToHashSet();

        var xaml = XDocument.Load(Path.Combine(app, "Views", "SettingsView.xaml"));
        var titles = xaml.Descendants().Where(e => e.Name.LocalName == "TextBlock"
            && (string?)e.Attribute("Style") == "{StaticResource SectionTitle}").ToList();

        Assert.NotEmpty(titles);
        foreach (var t in titles)
        {
            var tag = (string?)t.Attribute("Tag");
            Assert.True(tag != null && known.Contains(tag), $"Section {(string?)t.Attribute("Text")} has category '{tag}'");
        }
        // Every category of the list on the left has at least one section.
        Assert.Empty(known.Except(titles.Select(t => (string)t.Attribute("Tag")!)));
    }
}
