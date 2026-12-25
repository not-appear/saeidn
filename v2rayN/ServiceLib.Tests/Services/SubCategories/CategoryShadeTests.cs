namespace ServiceLib.Tests.Services.SubCategories;

// SaeidN S32: alternating category section shades. Adjacent sections
// must never share a shade — including when a category is hidden from
// the top dropdown (his "Suspended CF Subs") or a category is empty
// (it forms no section in the grouped lists).
public class CategoryShadeTests
{
    private static SubCategoryItem Cat(string id, string name, int sort, bool hidden = false)
        => new() { Id = id, Name = name, Sort = sort, Hidden = hidden };

    private static SubItem Sub(string id, string? categoryId)
        => new() { Id = id, Remarks = id, Url = "https://example.test/", CategoryId = categoryId };

    [Test]
    public async Task Shade_AlternatesAcrossCategoriesAndUncategorized()
    {
        var categories = new[]
        {
            Cat("cf", "Cloudflare Subs", 10),
            Cat("host", "My Host", 20),
            Cat("free", "Free Subs", 30),
            Cat("susp", "Suspended CF Subs", 40),
        };
        var subs = new[]
        {
            Sub("1", "cf"), Sub("2", "cf"), Sub("3", "host"),
            Sub("4", "free"), Sub("5", "susp"), Sub("6", null),
            SubCategoryLogic.CreateAllGroupItem("All"),
        };

        SubCategoryLogic.FillDisplay(subs, categories);

        // Every sub of a category carries that section's shade.
        await subs[0].CategoryShadeAlt.Should().BeFalse();
        await subs[1].CategoryShadeAlt.Should().BeFalse();
        await subs[2].CategoryShadeAlt.Should().BeTrue();
        await subs[3].CategoryShadeAlt.Should().BeFalse();
        await subs[4].CategoryShadeAlt.Should().BeTrue();
        await subs[5].CategoryShadeAlt.Should().BeFalse(); // Uncategorized after Suspended
        await subs[6].CategoryShadeAlt.Should().BeFalse(); // All: headerless, unshaded
        // With nothing hidden the two shades agree.
        await subs.All(t => t.CategoryShadeAlt == t.CategoryShadeAltAll).Should().BeTrue();
    }

    [Test]
    public async Task Shade_HiddenCategoryDoesNotLeaveNeighboursSameShadeInDropdown()
    {
        // His real layout with Suspended hidden: Cloudflare, My Host,
        // Free, (Suspended hidden), Uncategorized. Counting the hidden
        // section would leave Free and Uncategorized both unshaded and
        // adjacent in the top dropdown.
        var categories = new[]
        {
            Cat("cf", "Cloudflare Subs", 10),
            Cat("host", "My Host", 20),
            Cat("free", "Free Subs", 30),
            Cat("susp", "Suspended CF Subs", 40, hidden: true),
        };
        var subs = new[]
        {
            Sub("1", "cf"), Sub("2", "host"), Sub("3", "free"),
            Sub("4", "susp"), Sub("5", null),
        };

        SubCategoryLogic.FillDisplay(subs, categories);

        // Dropdown shade: visible sections alternate.
        await subs[0].CategoryShadeAlt.Should().BeFalse();
        await subs[1].CategoryShadeAlt.Should().BeTrue();
        await subs[2].CategoryShadeAlt.Should().BeFalse();
        await subs[4].CategoryShadeAlt.Should().BeTrue();
        // Settings shade: every section alternates, hidden included.
        await subs[0].CategoryShadeAltAll.Should().BeFalse();
        await subs[1].CategoryShadeAltAll.Should().BeTrue();
        await subs[2].CategoryShadeAltAll.Should().BeFalse();
        await subs[3].CategoryShadeAltAll.Should().BeTrue();
        await subs[4].CategoryShadeAltAll.Should().BeFalse();
    }

    [Test]
    public async Task Shade_EmptyCategoryFormsNoSectionAndDoesNotFlipParity()
    {
        var categories = new[]
        {
            Cat("a", "Alpha", 10),
            Cat("empty", "Empty", 20),
            Cat("b", "Beta", 30),
        };
        var subs = new[] { Sub("1", "a"), Sub("2", "b"), Sub("3", null) };

        SubCategoryLogic.FillDisplay(subs, categories);

        await subs[0].CategoryShadeAlt.Should().BeFalse();
        await subs[1].CategoryShadeAlt.Should().BeTrue();
        await subs[2].CategoryShadeAlt.Should().BeFalse();
    }
}
