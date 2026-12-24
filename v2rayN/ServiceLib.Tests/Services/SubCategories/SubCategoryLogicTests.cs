namespace ServiceLib.Tests.Services.SubCategories;

// SaeidN S25: subscription category logic — validation, grouping with
// counts, uncategorized section, search across categories.
public class SubCategoryLogicTests
{
    private static SubCategoryItem Cat(string id, string name, int sort)
        => new() { Id = id, Name = name, Sort = sort };

    private static SubItem Sub(string id, string remarks, string? categoryId = null, int sort = 0)
        => new()
        {
            Id = id,
            Remarks = remarks,
            Url = $"https://example.test/{id}",
            CategoryId = categoryId,
            Sort = sort,
        };

    [Test]
    public async Task Presets_AreSaeidsFourNamesWithStableIds()
    {
        await string.Join(",", SubCategoryLogic.Presets.Select(t => t.Name))
            .Should().BeEqualTo("Cloudflare Subs,My Host,Free Subs,Suspended CF Subs");
        await string.Join(",", SubCategoryLogic.Presets.Select(t => t.Id))
            .Should().BeEqualTo(
                "saeidn-cat-cloudflare-subs,saeidn-cat-my-host,saeidn-cat-free-subs,saeidn-cat-suspended-cf-subs");
    }

    [Test]
    public async Task ValidateName_RejectsBlankReservedAndDuplicate()
    {
        var existing = new[] { Cat("a", "Free Subs", 10) };
        await (SubCategoryLogic.ValidateName("  ", existing) != null).Should().BeTrue();
        await (SubCategoryLogic.ValidateName("uncategorized", existing) != null).Should().BeTrue();
        await (SubCategoryLogic.ValidateName(" free subs ", existing) != null).Should().BeTrue();
        // Renaming may keep its own name; a new name is fine.
        await (SubCategoryLogic.ValidateName("Free Subs", existing, "a") == null).Should().BeTrue();
        await (SubCategoryLogic.ValidateName("My Host", existing) == null).Should().BeTrue();
    }

    [Test]
    public async Task GroupSections_OrderCountsEmptyAndUncategorizedLast()
    {
        var categories = new[] { Cat("b", "Beta", 20), Cat("a", "Alpha", 10), Cat("e", "Empty", 30) };
        var subs = new[]
        {
            Sub("1", "one", "b", 2),
            Sub("2", "two", "a", 1),
            Sub("3", "three", null, 3),
            Sub("4", "four", "missing-id", 4),
            Sub("5", "five", "b", 1),
            new SubItem { Id = string.Empty, Remarks = "All" },
        };

        var sections = SubCategoryLogic.GroupSections(subs, categories);

        await string.Join(",", sections.Select(t => $"{t.Name}:{t.Count}"))
            .Should().BeEqualTo("Alpha:1,Beta:2,Empty:0,Uncategorized:2");
        // Inside a section the incoming (Sort) order is kept.
        await string.Join(",", sections[1].Subs.Select(t => t.Id)).Should().BeEqualTo("1,5");
        await sections[^1].IsUncategorized.Should().BeTrue();
    }

    [Test]
    public async Task GroupSections_FilterSearchesAcrossCategories()
    {
        var categories = new[] { Cat("a", "Cloudflare Subs", 10), Cat("b", "My Host", 20) };
        var subs = new[]
        {
            Sub("1", "cf-one", "a"),
            Sub("2", "cf-two", "a"),
            Sub("3", "host-one", "b"),
            Sub("4", "loose", null),
        };

        // Typing a category name shows its whole section only.
        var byCategory = SubCategoryLogic.GroupSections(subs, categories, "cloudflare");
        await string.Join(",", byCategory.Select(t => $"{t.Name}:{t.Count}"))
            .Should().BeEqualTo("Cloudflare Subs:2");

        // Typing a sub name finds it inside its category.
        var byName = SubCategoryLogic.GroupSections(subs, categories, "host-one");
        await string.Join(",", byName.Select(t => $"{t.Name}:{t.Count}"))
            .Should().BeEqualTo("My Host:1");

        var none = SubCategoryLogic.GroupSections(subs, categories, "no-such-thing");
        await none.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task FillDisplay_AllGroupFirstUnknownIsUncategorized()
    {
        var all = new SubItem { Id = string.Empty, Remarks = "All" };
        var known = Sub("1", "one", "a");
        var unknown = Sub("2", "two", "gone");
        SubCategoryLogic.FillDisplay([all, known, unknown], [Cat("a", "Alpha", 10)]);

        await all.CategoryName.Should().BeEqualTo(string.Empty);
        await all.CategorySort.Should().BeEqualTo(SubCategoryLogic.AllGroupSort);
        await known.CategoryName.Should().BeEqualTo("Alpha");
        await known.CategorySort.Should().BeEqualTo(10);
        await unknown.CategoryName.Should().BeEqualTo(SubCategoryLogic.UncategorizedName);
        await unknown.CategorySort.Should().BeEqualTo(SubCategoryLogic.UncategorizedSort);
    }
}
