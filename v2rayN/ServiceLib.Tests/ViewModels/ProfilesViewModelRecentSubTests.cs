using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

// SaeidN: recent-groups chips beside the group selector dropdown.
public class ProfilesViewModelRecentSubTests
{
    private static SubItem Sub(string id) => new() { Id = id, Remarks = id };

    [Test]
    public async Task PushRecentSub_MostRecentFirstAndDeduplicated()
    {
        var recent = new List<SubItem> { Sub("a"), Sub("b"), Sub("c") };

        var result = ProfilesViewModel.PushRecentSub(recent, Sub("b"));

        await string.Join(",", result.Select(t => t.Id)).Should().BeEqualTo("b,a,c");
    }

    [Test]
    public async Task PushRecentSub_CappedSoChipRowNeverGrows()
    {
        var recent = Enumerable.Range(0, 20).Select(i => Sub($"s{i}")).ToList();

        var result = ProfilesViewModel.PushRecentSub(recent, Sub("new"));

        await result.Count.Should().BeEqualTo(5);
        await result[0].Id.Should().BeEqualTo("new");
    }

    [Test]
    public async Task PushRecentSub_AllGroupWithNullIdWorks()
    {
        var all = new SubItem { Remarks = "All" };
        var recent = new List<SubItem> { Sub("a"), all };

        var result = ProfilesViewModel.PushRecentSub(recent, all);

        await result.Count.Should().BeEqualTo(2);
        await result[0].Id.Should().BeNull();
        await result[1].Id.Should().BeEqualTo("a");
    }
}
