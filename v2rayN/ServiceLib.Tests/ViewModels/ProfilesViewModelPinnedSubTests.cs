using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

// SaeidN: pinned groups stay as chips beside the group selector dropdown.
public class ProfilesViewModelPinnedSubTests
{
    private static SubItem Sub(string? id, bool pinned = false) => new() { Id = id, Remarks = id ?? "All", Pinned = pinned };

    [Test]
    public async Task PinnedSubs_OnlyPinnedInOrderAllGroupExcluded()
    {
        var subs = new List<SubItem>
        {
            Sub(null, pinned: true),
            Sub("a"),
            Sub("b", pinned: true),
            Sub("c", pinned: true),
            Sub("d"),
        };

        var result = ProfilesViewModel.PinnedSubs(subs);

        await string.Join(",", result.Select(t => t.Id)).Should().BeEqualTo("b,c");
    }

    [Test]
    public async Task SetSubPinned_PersistsAcrossQueries()
    {
        TestDatabase.Initialize();
        var item = new SubItem { Id = Guid.NewGuid().ToString("N"), Remarks = "pin-test", Url = "https://example.test/sub" };
        try
        {
            await SQLiteHelper.Instance.InsertAsync(item);

            await (await ConfigDbHandler.SetSubPinned(item.Id, true)).Should().BeEqualTo(0);
            await (await ConfigDbQuery.GetSubItem(item.Id))!.Pinned.Should().BeTrue();

            await (await ConfigDbHandler.SetSubPinned(item.Id, false)).Should().BeEqualTo(0);
            await (await ConfigDbQuery.GetSubItem(item.Id))!.Pinned.Should().BeFalse();

            await (await ConfigDbHandler.SetSubPinned("missing-id", true)).Should().BeEqualTo(-1);
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(item);
        }
    }
}

// SaeidN: a refresh must not reset the group being viewed back to "All".
public class ProfilesViewModelSelectedSubTests
{
    private static SubItem Sub(string? id) => new() { Id = id, Remarks = id ?? "All" };

    [Test]
    public async Task ResolveSelectedSub_KeepsCurrentGroup()
    {
        var subs = new List<SubItem> { Sub(null), Sub("a"), Sub("b") };
        await ProfilesViewModel.ResolveSelectedSub(subs, "b", "a")!.Id.Should().BeEqualTo("b");
    }

    [Test]
    public async Task ResolveSelectedSub_FallsBackToSavedThenAll()
    {
        var subs = new List<SubItem> { Sub(null), Sub("a") };
        await ProfilesViewModel.ResolveSelectedSub(subs, "gone", "a")!.Id.Should().BeEqualTo("a");
        await ProfilesViewModel.ResolveSelectedSub(subs, "gone", "also-gone")!.Remarks.Should().BeEqualTo("All");
        await ProfilesViewModel.ResolveSelectedSub(subs, null, null)!.Remarks.Should().BeEqualTo("All");
    }
}
