namespace ServiceLib.Services.SubCategories;

// SaeidN S25: subscription categories — pure logic (no DB, no UI), so the
// grouping/search/validation rules are unit-tested directly. Storage is
// guiNDB.db: SubCategoryItem + SubItem.CategoryId (see SubCategoryItem).
public static class SubCategoryLogic
{
    // Section label for subscriptions with no category. Reserved: a user
    // category with this name would merge into that section, so creating
    // or renaming to it is rejected.
    public const string UncategorizedName = "Uncategorized";

    // Display sort key of the uncategorized section: always last. The
    // synthetic "All" group (empty id, main dropdown only) sorts first
    // with an empty section name, so it shows without a header.
    public const int UncategorizedSort = int.MaxValue;
    public const int AllGroupSort = -1;

    // Preset categories Saeid asked for (2026-12-24), seeded once on
    // first run and fully editable afterwards. Deterministic ids so a
    // script pre-categorizing a backup can reference them exactly.
    public static readonly IReadOnlyList<SubCategoryItem> Presets =
    [
        new() { Id = "saeidn-cat-cloudflare-subs", Name = "Cloudflare Subs", Sort = 10 },
        new() { Id = "saeidn-cat-my-host", Name = "My Host", Sort = 20 },
        new() { Id = "saeidn-cat-free-subs", Name = "Free Subs", Sort = 30 },
        new() { Id = "saeidn-cat-suspended-cf-subs", Name = "Suspended CF Subs", Sort = 40 },
    ];

    public const string SeededMetaId = "seeded";

    /// <summary>Trimmed name, or null when blank.</summary>
    public static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed.IsNullOrEmpty() ? null : trimmed;
    }

    /// <summary>
    /// Why <paramref name="name"/> cannot be used, or null when it can.
    /// <paramref name="existing"/> is every category; the one being
    /// renamed (<paramref name="selfId"/>) may keep its own name.
    /// </summary>
    public static string? ValidateName(string? name, IEnumerable<SubCategoryItem> existing, string? selfId = null)
    {
        var normalized = NormalizeName(name);
        if (normalized == null)
        {
            return "Category name is empty.";
        }
        if (string.Equals(normalized, UncategorizedName, StringComparison.OrdinalIgnoreCase))
        {
            return $"'{UncategorizedName}' is reserved for subscriptions without a category.";
        }
        var duplicate = existing.Any(t =>
            t.Id != selfId
            && string.Equals(NormalizeName(t.Name), normalized, StringComparison.OrdinalIgnoreCase));
        return duplicate ? $"A category named '{normalized}' already exists." : null;
    }

    public static SubCategoryItem? FindByName(IEnumerable<SubCategoryItem> categories, string? name)
    {
        var normalized = NormalizeName(name);
        if (normalized == null)
        {
            return null;
        }
        return categories.FirstOrDefault(t =>
            string.Equals(NormalizeName(t.Name), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Categories in display order: Sort, then name.</summary>
    public static List<SubCategoryItem> Ordered(IEnumerable<SubCategoryItem> categories)
        => categories
            .OrderBy(t => t.Sort)
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// Fill each sub's display CategoryName/CategorySort from its stored
    /// CategoryId. Unknown ids (category deleted by a script, stale
    /// backup) read as uncategorized instead of breaking the list; the
    /// synthetic "All" entry (empty id) gets the empty, first section.
    /// </summary>
    public static void FillDisplay(IEnumerable<SubItem> subs, IReadOnlyList<SubCategoryItem> categories)
    {
        var byId = categories
            .Where(t => t.Id.IsNotEmpty())
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var sub in subs)
        {
            if (sub.Id.IsNullOrEmpty())
            {
                sub.CategoryName = string.Empty;
                sub.CategorySort = AllGroupSort;
            }
            else if (sub.CategoryId.IsNotEmpty() && byId.TryGetValue(sub.CategoryId!, out var category))
            {
                sub.CategoryName = category.Name;
                sub.CategorySort = category.Sort;
            }
            else
            {
                sub.CategoryName = UncategorizedName;
                sub.CategorySort = UncategorizedSort;
            }
        }
    }

    /// <summary>
    /// Search across categories: a sub matches on its name, its URL or
    /// its category name (so typing a category shows the whole section).
    /// </summary>
    public static bool MatchesFilter(SubItem sub, string? filter)
    {
        var text = filter?.Trim();
        if (text.IsNullOrEmpty())
        {
            return true;
        }
        return Contains(sub.Remarks, text)
               || Contains(sub.Url, text)
               || Contains(sub.CategoryName, text);
    }

    private static bool Contains(string? value, string text)
        => value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;

    public sealed record Section(string Name, int Sort, bool IsUncategorized, List<SubItem> Subs)
    {
        public int Count => Subs.Count;
    }

    /// <summary>
    /// The grouped list model: one section per category (empty ones
    /// included, count 0), then the uncategorized section when it has
    /// subs. With a filter, only matching subs stay and sections left
    /// empty drop out. Subs keep their incoming (Sort) order inside a
    /// section. The synthetic "All" entry is not a subscription and is
    /// excluded.
    /// </summary>
    public static List<Section> GroupSections(
        IEnumerable<SubItem> subs,
        IReadOnlyList<SubCategoryItem> categories,
        string? filter = null)
    {
        var real = subs.Where(t => t.Id.IsNotEmpty()).ToList();
        FillDisplay(real, categories);
        var filtering = NormalizeName(filter) != null;
        var visible = filtering ? real.Where(t => MatchesFilter(t, filter)).ToList() : real;

        var sections = new List<Section>();
        foreach (var category in Ordered(categories))
        {
            var members = visible.Where(t => t.CategoryId == category.Id).ToList();
            if (filtering && members.Count == 0)
            {
                continue;
            }
            sections.Add(new Section(category.Name, category.Sort, false, members));
        }
        var knownIds = categories.Select(t => t.Id).ToHashSet();
        var uncategorized = visible
            .Where(t => t.CategoryId.IsNullOrEmpty() || !knownIds.Contains(t.CategoryId))
            .ToList();
        if (uncategorized.Count > 0)
        {
            sections.Add(new Section(UncategorizedName, UncategorizedSort, true, uncategorized));
        }
        return sections;
    }
}

// SaeidN S25: outcome of a category create/rename/delete/assign, with a
// user-readable English error when it did not happen.
public sealed record CategoryOpResult(bool Ok, string? Error, SubCategoryItem? Category)
{
    public static CategoryOpResult Success(SubCategoryItem? category = null) => new(true, null, category);
    public static CategoryOpResult Fail(string error) => new(false, error, null);
}
