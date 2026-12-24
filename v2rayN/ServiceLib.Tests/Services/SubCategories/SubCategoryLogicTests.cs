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

    // SaeidN S30: main group dropdown parity — All, then Favorites,
    // then categories in Sort order with subs by their own Sort,
    // hidden categories excluded, Uncategorized last. Simulates the
    // WPF GroupSelector view (sort CategorySort/CategoryName/Sort,
    // filter IsVisibleInTopSelector) over the list RefreshSubscriptions
    // builds: real subs filled by FillDisplay, synthetic All/Favorites
    // inserted afterwards. Regression: a bare "All" SubItem kept the
    // Uncategorized/int.MaxValue field defaults, so Favorites came
    // first and "All" merged into the bottom Uncategorized section.
    [Test]
    public async Task DropdownOrder_AllFavoritesCategoriesHiddenUncategorized()
    {
        var hidden = Cat("h", "Hidden", 5);
        hidden.Hidden = true;
        var categories = new[] { Cat("b", "Beta", 20), hidden, Cat("a", "Alpha", 10) };
        var subs = new List<SubItem>
        {
            Sub("b2", "beta-two", "b", 40),
            Sub("u1", "loose", null, 10),
            Sub("a2", "alpha-two", "a", 30),
            Sub("h1", "hidden-one", "h", 10),
            Sub("a1", "alpha-one", "a", 20),
            Sub("b1", "beta-one", "b", 10),
            Sub("u2", "stale", "gone", 5),
        };
        SubCategoryLogic.FillDisplay(subs, categories);
        subs.Insert(0, FavoritesLogic.CreateGroupItem());
        subs.Insert(0, SubCategoryLogic.CreateAllGroupItem("All"));

        var dropdown = subs
            .Where(t => SubCategoryLogic.IsVisibleInTopSelector(t, null))
            .OrderBy(t => t.CategorySort)
            .ThenBy(t => t.CategoryName)
            .ThenBy(t => t.Sort)
            .ToList();

        await string.Join(",", dropdown.Select(t => t.Remarks)).Should().BeEqualTo(
            "All,★ Favorites,alpha-one,alpha-two,beta-one,beta-two,stale,loose");
        // Headerless top section: All + Favorites share the empty name.
        await dropdown[0].CategoryName.Should().BeEqualTo(string.Empty);
        await dropdown[1].CategoryName.Should().BeEqualTo(string.Empty);
        await dropdown[^1].CategoryName.Should().BeEqualTo(SubCategoryLogic.UncategorizedName);
    }

    // SaeidN S26: reordering categories and subscriptions.
    [Test]
    public async Task MovedCategories_UpDownTopBottomRenumbersAndEdgesAreNoOps()
    {
        // Fresh rows per call: a move renumbers the Sort values it got.
        static SubCategoryItem[] Categories() =>
            [Cat("a", "Alpha", 10), Cat("b", "Beta", 20), Cat("c", "Gamma", 20)];

        // Duplicate Sort (b/c both 20) still moves deterministically.
        var up = SubCategoryLogic.MovedCategories(Categories(), "c", EMove.Up);
        await string.Join(",", up!.Select(t => $"{t.Id}:{t.Sort}")).Should().BeEqualTo("a:10,c:20,b:30");

        var top = SubCategoryLogic.MovedCategories(Categories(), "c", EMove.Top);
        await string.Join(",", top!.Select(t => t.Id)).Should().BeEqualTo("c,a,b");

        var bottom = SubCategoryLogic.MovedCategories(Categories(), "a", EMove.Bottom);
        await string.Join(",", bottom!.Select(t => t.Id)).Should().BeEqualTo("b,c,a");

        // Edges and unknown ids change nothing.
        await (SubCategoryLogic.MovedCategories(Categories(), "a", EMove.Up) == null).Should().BeTrue();
        await (SubCategoryLogic.MovedCategories(Categories(), "c", EMove.Down) == null).Should().BeTrue();
        await (SubCategoryLogic.MovedCategories(Categories(), "nope", EMove.Up) == null).Should().BeTrue();
    }

    [Test]
    public async Task MovedSubsWithinCategory_OnlySwapsInsideOwnCategory()
    {
        var categories = new[] { Cat("a", "Alpha", 10), Cat("b", "Beta", 20) };
        // Interleaved flat order; a2 moving up must swap with a1, not b1.
        var subs = new[]
        {
            Sub("a1", "a-one", "a", 10),
            Sub("b1", "b-one", "b", 20),
            Sub("a2", "a-two", "a", 30),
            Sub("a3", "a-three", "a", 30),
            Sub("u1", "loose", null, 40),
            Sub("u2", "stale", "gone", 50),
        };

        var up = SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "a2", EMove.Up);
        await string.Join(",", up!.Where(t => t.CategoryId == "a").Select(t => t.Id))
            .Should().BeEqualTo("a2,a1,a3");
        // Other category untouched, Sort renumbered 10,20,... flat.
        await string.Join(",", up!.Select(t => t.Sort)).Should().BeEqualTo("10,20,30,40,50,60");

        var bottom = SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "a1", EMove.Bottom);
        await string.Join(",", bottom!.Where(t => t.CategoryId == "a").Select(t => t.Id))
            .Should().BeEqualTo("a2,a3,a1");

        var top = SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "a3", EMove.Top);
        await string.Join(",", top!.Where(t => t.CategoryId == "a").Select(t => t.Id))
            .Should().BeEqualTo("a3,a1,a2");

        // Uncategorized bucket includes stale unknown CategoryIds.
        var looseUp = SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "u2", EMove.Up);
        await string.Join(",", looseUp!.Where(t => t.Id.StartsWith('u')).Select(t => t.Id))
            .Should().BeEqualTo("u2,u1");

        // First in its category cannot move up even though other rows
        // sit above it in the flat list; likewise last cannot move down.
        await (SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "b1", EMove.Up) == null)
            .Should().BeTrue();
        await (SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "a3", EMove.Down) == null)
            .Should().BeTrue();
        await (SubCategoryLogic.MovedSubsWithinCategory(subs, categories, "nope", EMove.Up) == null)
            .Should().BeTrue();
    }

    // SaeidN S26: hidden categories leave the top selector only.
    [Test]
    public async Task HiddenCategory_TopSelectorVisibilityKeepsSelectedGroup()
    {
        var hidden = Cat("h", "Suspended CF Subs", 40);
        hidden.Hidden = true;
        var categories = new[] { Cat("a", "Alpha", 10), hidden };
        var subs = new[]
        {
            Sub("1", "shown", "a"),
            Sub("2", "hidden-one", "h"),
            Sub("3", "loose", null),
            new SubItem { Id = string.Empty, Remarks = "All" },
        };
        SubCategoryLogic.FillDisplay(subs, categories);

        await subs[0].CategoryHidden.Should().BeFalse();
        await subs[1].CategoryHidden.Should().BeTrue();
        await subs[2].CategoryHidden.Should().BeFalse();
        await subs[3].CategoryHidden.Should().BeFalse();

        // Hidden sub is out of the top selector, unless it is the
        // currently selected group (closed box must keep showing it).
        await SubCategoryLogic.IsVisibleInTopSelector(subs[1], "1").Should().BeFalse();
        await SubCategoryLogic.IsVisibleInTopSelector(subs[1], "2").Should().BeTrue();
        await SubCategoryLogic.IsVisibleInTopSelector(subs[0], null).Should().BeTrue();
        await SubCategoryLogic.IsVisibleInTopSelector(subs[3], null).Should().BeTrue();

        // Grouped settings sections still include the hidden category.
        var sections = SubCategoryLogic.GroupSections(subs, categories);
        await string.Join(",", sections.Select(t => $"{t.Name}:{t.Count}"))
            .Should().BeEqualTo("Alpha:1,Suspended CF Subs:1,Uncategorized:1");
    }

    // SaeidN S26: persisted collapse state fills the group headers.
    [Test]
    public async Task Collapsed_FillsDisplayAndUncategorizedFlag()
    {
        var collapsed = Cat("c", "Gamma", 30);
        collapsed.Collapsed = true;
        var categories = new[] { Cat("a", "Alpha", 10), collapsed };
        var subs = new[]
        {
            Sub("1", "open", "a"),
            Sub("2", "folded", "c"),
            Sub("3", "loose", null),
            new SubItem { Id = string.Empty, Remarks = "All" },
        };
        SubCategoryLogic.FillDisplay(subs, categories, uncategorizedCollapsed: true);

        await subs[0].CategoryExpanded.Should().BeTrue();
        await subs[1].CategoryCollapsed.Should().BeTrue();
        await subs[1].CategoryExpanded.Should().BeFalse();
        await subs[2].CategoryCollapsed.Should().BeTrue();
        await subs[3].CategoryExpanded.Should().BeTrue();

        // The Expander's two-way binding flips the same flag.
        subs[1].CategoryExpanded = true;
        await subs[1].CategoryCollapsed.Should().BeFalse();
    }
}
