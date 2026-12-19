using TUnit.Assertions.Enums;
using ServiceLib.Services.PerApp;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.Services;

// SaeidN: Per-App picker catalog merge/filter and legacy bare-name matching.
public class WindowsAppCatalogTests
{
    private static AppCatalogEntry Entry(string label, string path, bool system = false)
        => new() { Label = label, ExePath = path, IsSystem = system };

    [Test]
    public async Task Merge_DedupesByPathAndDropsUninstallers()
    {
        var merged = WindowsAppCatalog.Merge(
        [
            Entry("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe"),
            Entry("Mozilla Firefox", @"c:\program files\mozilla firefox\FIREFOX.EXE"),
            Entry("Uninstall Firefox", @"C:\Program Files\Mozilla Firefox\uninstall\helper.exe"),
            Entry("unins000", @"C:\Apps\unins000.exe"),
            Entry("Readme", @"C:\Apps\readme.txt"),
            Entry("Chrome", @"C:\Program Files\Google\Chrome\chrome.exe"),
        ]);

        await merged.Count.Should().BeEqualTo(2);
        await merged[0].Label.Should().BeEqualTo("Chrome");
        await merged[1].Label.Should().BeEqualTo("Firefox");
    }

    [Test]
    public async Task IsSystemPath_UnderWindowsDirOnly()
    {
        await WindowsAppCatalog.IsSystemPath(@"C:\Windows\System32\notepad.exe", @"C:\Windows").Should().BeTrue();
        await WindowsAppCatalog.IsSystemPath(@"C:\WindowsApps\app.exe", @"C:\Windows").Should().BeFalse();
        await WindowsAppCatalog.IsSystemPath(@"D:\Apps\app.exe", @"C:\Windows").Should().BeFalse();
    }

    [Test]
    public async Task LegacyBareName_PreChecksCatalogRowAndIsPreserved()
    {
        var catalog = new List<AppCatalogEntry>
        {
            Entry("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe"),
            Entry("Chrome", @"C:\Program Files\Google\Chrome\chrome.exe"),
        };
        var rows = PerAppPickerViewModel.BuildRows(catalog, ["firefox.exe"]);

        var firefox = rows.Single(t => t.ExeName == "firefox.exe");
        await firefox.IsSelected.Should().BeTrue();
        await PerAppPickerViewModel.CollectSelection(rows).Should().BeEquivalentTo(["firefox.exe"], CollectionOrdering.Matching);

        firefox.IsSelected = false;
        await PerAppPickerViewModel.CollectSelection(rows).Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task UnknownSelectedEntry_GetsSyntheticRow()
    {
        var rows = PerAppPickerViewModel.BuildRows([], [@"D:\Tools\custom.exe", "oldapp.exe"]);

        await rows.Count.Should().BeEqualTo(2);
        await rows.All(t => t.IsSelected).Should().BeTrue();
        await PerAppPickerViewModel.CollectSelection(rows)
            .Should().BeEquivalentTo([@"D:\Tools\custom.exe", "oldapp.exe"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FullPathSelection_MatchesOnlyItself()
    {
        var entry = Entry("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe");
        await WindowsAppCatalog.MatchesSelection(entry, @"C:\Other\firefox.exe").Should().BeFalse();
        await WindowsAppCatalog.MatchesSelection(entry, "FIREFOX.EXE").Should().BeTrue();
    }
}
