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

// SaeidN: the group dropdown must only write back a genuinely different
// group. Transient nulls (typing/filtering) and no-op re-sets (binding and
// restore paths) fed the selection/text/filter loop that hung the app.
public class ProfilesViewModelSubSelectionTests
{
    private static SubItem Sub(string? id) => new() { Id = id, Remarks = id ?? "All" };

    [Test]
    public async Task ShouldAcceptSubSelection_RejectsNullAndNoOps()
    {
        var all = Sub(null);
        var a = Sub("a");
        await ProfilesViewModel.ShouldAcceptSubSelection(a, null).Should().BeFalse();
        await ProfilesViewModel.ShouldAcceptSubSelection(a, a).Should().BeFalse();
        await ProfilesViewModel.ShouldAcceptSubSelection(a, Sub("a")).Should().BeFalse();
        await ProfilesViewModel.ShouldAcceptSubSelection(all, Sub(null)).Should().BeFalse();
        await ProfilesViewModel.ShouldAcceptSubSelection(null, all).Should().BeFalse();
    }

    [Test]
    public async Task ShouldAcceptSubSelection_AcceptsRealChanges()
    {
        var all = Sub(null);
        var a = Sub("a");
        await ProfilesViewModel.ShouldAcceptSubSelection(all, a).Should().BeTrue();
        await ProfilesViewModel.ShouldAcceptSubSelection(a, all).Should().BeTrue();
        await ProfilesViewModel.ShouldAcceptSubSelection(a, Sub("b")).Should().BeTrue();
        await ProfilesViewModel.ShouldAcceptSubSelection(null, a).Should().BeTrue();
    }

    [Test]
    public async Task FeedbackStorm_ConvergesAfterOneAccept()
    {
        // Simulate binding + restore + currency all writing the picked
        // group (and transient nulls) back repeatedly: exactly one accept.
        var current = Sub("a");
        var picked = Sub("b");
        var accepts = 0;
        for (var i = 0; i < 1000; i++)
        {
            foreach (var value in new SubItem?[] { picked, null, Sub("b"), picked })
            {
                if (ProfilesViewModel.ShouldAcceptSubSelection(current, value))
                {
                    current = value!;
                    accepts++;
                }
            }
        }
        await accepts.Should().BeEqualTo(1);
        await current.Id.Should().BeEqualTo("b");
    }

    // SaeidN S12: chip highlight flag notifies, so the active pinned
    // group can be shown green.
    [Test]
    public async Task IsPinnedActive_NotifiesOnChange()
    {
        var sub = Sub("a", pinned: true);
        var notified = 0;
        sub.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SubItem.IsPinnedActive))
            {
                notified++;
            }
        };

        sub.IsPinnedActive = true;
        sub.IsPinnedActive = true;
        sub.IsPinnedActive = false;

        await notified.Should().BeEqualTo(2);
    }
}
