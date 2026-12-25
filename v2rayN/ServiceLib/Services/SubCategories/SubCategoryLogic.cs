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

    /// <summary>
    /// The synthetic "All" entry for the group dropdowns: headerless
    /// section (empty CategoryName), first in the list (CategorySort
    /// AllGroupSort, Sort 0; "★ Favorites" follows with Sort 1).
    /// It must carry its display fields itself: callers insert it after
    /// ConfigDbQuery.SubItems() has filled the real subscriptions, so
    /// FillDisplay never sees it — a bare <c>new SubItem</c> keeps the
    /// field defaults (CategoryName "Uncategorized", CategorySort
    /// int.MaxValue) and the grouped dropdown then merges "All" into
    /// the uncategorized section at the bottom, behind Favorites
    /// (SaeidN S30 parity fix; that was the S25–S29 behaviour).
    /// </summary>
    public static SubItem CreateAllGroupItem(string remarks) => new()
    {
        Remarks = remarks,
        Sort = 0,
        CategoryName = string.Empty,
        CategorySort = AllGroupSort,
        CategoryHidden = false,
        CategoryCollapsed = false,
    };

    public const string SeededMetaId = "seeded";

    // SaeidN S26: SubCategoryMetaItem row holding the uncategorized
    // section's collapsed state ('1' = collapsed), since it has no
    // SubCategoryItem row of its own.
    public const string UncategorizedCollapsedMetaId = "uncategorized-collapsed";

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
    public static void FillDisplay(IEnumerable<SubItem> subs, IReadOnlyList<SubCategoryItem> categories,
        bool uncategorizedCollapsed = false)
    {
        var subList = subs as IReadOnlyList<SubItem> ?? subs.ToList();
        var byId = categories
            .Where(t => t.Id.IsNotEmpty())
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First());

        // SaeidN S32: alternating section shades. Only categories that
        // actually have subscriptions in this list form a section, so
        // parity is counted over those, in display order; Uncategorized
        // (when present) is the section after the last category. The
        // dropdown shade skips hidden categories (they form no section
        // there); the settings shade counts them. A hidden category
        // itself takes the shade it has in settings in both, so its
        // pinned chip / the selected-group exception never looks
        // unshaded next to a shaded neighbour.
        var presentIds = subList
            .Where(t => t.Id.IsNotEmpty() && !FavoritesLogic.IsFavoritesGroup(t.Id)
                        && t.CategoryId.IsNotEmpty() && byId.ContainsKey(t.CategoryId!))
            .Select(t => t.CategoryId!)
            .ToHashSet();
        var hasUncategorized = subList.Any(t =>
            t.Id.IsNotEmpty() && !FavoritesLogic.IsFavoritesGroup(t.Id)
            && (t.CategoryId.IsNullOrEmpty() || !byId.ContainsKey(t.CategoryId!)));
        var shadeAll = new Dictionary<string, bool>();
        var shadeVisible = new Dictionary<string, bool>();
        var allIndex = 0;
        var visibleIndex = 0;
        foreach (var category in Ordered(categories))
        {
            if (!presentIds.Contains(category.Id))
            {
                continue;
            }
            shadeAll[category.Id] = allIndex++ % 2 == 1;
            if (!category.Hidden)
            {
                shadeVisible[category.Id] = visibleIndex++ % 2 == 1;
            }
        }
        var uncategorizedShadeAll = hasUncategorized && allIndex % 2 == 1;
        var uncategorizedShadeVisible = hasUncategorized && visibleIndex % 2 == 1;

        foreach (var sub in subList)
        {
            // SaeidN S28: the synthetic Favorites group sits headerless
            // beside "All" at the top, never in a category section.
            if (sub.Id.IsNullOrEmpty() || FavoritesLogic.IsFavoritesGroup(sub.Id))
            {
                sub.CategoryName = string.Empty;
                sub.CategorySort = AllGroupSort;
                sub.CategoryHidden = false;
                sub.CategoryCollapsed = false;
                sub.CategoryShadeAlt = false;
                sub.CategoryShadeAltAll = false;
            }
            else if (sub.CategoryId.IsNotEmpty() && byId.TryGetValue(sub.CategoryId!, out var category))
            {
                sub.CategoryName = category.Name;
                sub.CategorySort = category.Sort;
                sub.CategoryHidden = category.Hidden;
                sub.CategoryCollapsed = category.Collapsed;
                sub.CategoryShadeAltAll = shadeAll.GetValueOrDefault(category.Id);
                sub.CategoryShadeAlt = category.Hidden
                    ? sub.CategoryShadeAltAll
                    : shadeVisible.GetValueOrDefault(category.Id);
            }
            else
            {
                sub.CategoryName = UncategorizedName;
                sub.CategorySort = UncategorizedSort;
                sub.CategoryHidden = false;
                sub.CategoryCollapsed = uncategorizedCollapsed;
                sub.CategoryShadeAlt = uncategorizedShadeVisible;
                sub.CategoryShadeAltAll = uncategorizedShadeAll;
            }
        }
    }

    /// <summary>
    /// SaeidN S26: may this sub appear in the main window's top group
    /// selector? Subs of a hidden category may not — except the
    /// currently selected group, which must stay in the dropdown view
    /// or WPF clears the (two-way bound) selection and the closed box
    /// loses the active group. Settings lists never use this filter.
    /// </summary>
    public static bool IsVisibleInTopSelector(SubItem sub, string? selectedSubId)
        => !sub.CategoryHidden || sub.Id == selectedSubId;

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

    // SaeidN S26: reordering. Both moves renumber Sort as 10, 20, 30, ...
    // in the new order (so duplicate/legacy Sort values can never make a
    // move a silent no-op) and return null when the move changes nothing
    // (already at the edge, or the id is unknown). The caller persists
    // the Sort values; nothing else about the rows is touched.

    private static int TargetIndex(int index, int count, EMove move) => move switch
    {
        EMove.Top => 0,
        EMove.Up => index - 1,
        EMove.Down => index + 1,
        EMove.Bottom => count - 1,
        _ => index,
    };

    /// <summary>
    /// Categories with <paramref name="id"/> moved, in display order and
    /// renumbered. Uncategorized is not a stored category, so it can
    /// never be moved: it always stays last (UncategorizedSort).
    /// </summary>
    public static List<SubCategoryItem>? MovedCategories(
        IReadOnlyList<SubCategoryItem> categories, string id, EMove move)
    {
        var ordered = Ordered(categories);
        var index = ordered.FindIndex(t => t.Id == id);
        if (index < 0)
        {
            return null;
        }
        var target = TargetIndex(index, ordered.Count, move);
        if (target == index || target < 0 || target >= ordered.Count)
        {
            return null;
        }
        var item = ordered[index];
        ordered.RemoveAt(index);
        ordered.Insert(target, item);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Sort = (i + 1) * 10;
        }
        return ordered;
    }

    /// <summary>
    /// Subscriptions (<paramref name="subs"/> in current Sort order) with
    /// <paramref name="subId"/> moved within its own category only: Up /
    /// Down swap with the previous / next subscription of the same
    /// category, Top / Bottom go to that category's first / last place.
    /// Other categories keep their relative order. Subs with no category
    /// (or a stale unknown CategoryId) form the uncategorized bucket.
    /// The returned flat list is renumbered; the grouped lists sort by
    /// category, then Sort, so they show exactly this order per section.
    /// </summary>
    public static List<SubItem>? MovedSubsWithinCategory(
        IReadOnlyList<SubItem> subs,
        IReadOnlyList<SubCategoryItem> categories,
        string subId,
        EMove move)
    {
        var knownIds = categories.Select(t => t.Id).ToHashSet();
        string Bucket(SubItem sub) =>
            sub.CategoryId.IsNotEmpty() && knownIds.Contains(sub.CategoryId!) ? sub.CategoryId! : string.Empty;

        var flat = subs.Where(t => t.Id.IsNotEmpty()).ToList();
        var item = flat.FirstOrDefault(t => t.Id == subId);
        if (item == null)
        {
            return null;
        }
        var bucket = flat.Where(t => Bucket(t) == Bucket(item)).ToList();
        var index = bucket.IndexOf(item);
        var target = TargetIndex(index, bucket.Count, move);
        if (target == index || target < 0 || target >= bucket.Count)
        {
            return null;
        }
        var neighbour = bucket[target];
        flat.Remove(item);
        var insertAt = flat.IndexOf(neighbour) + (target > index ? 1 : 0);
        flat.Insert(insertAt, item);
        for (var i = 0; i < flat.Count; i++)
        {
            flat[i].Sort = (i + 1) * 10;
        }
        return flat;
    }
}

// SaeidN S25: outcome of a category create/rename/delete/assign, with a
// user-readable English error when it did not happen.
public sealed record CategoryOpResult(bool Ok, string? Error, SubCategoryItem? Category)
{
    public static CategoryOpResult Success(SubCategoryItem? category = null) => new(true, null, category);
    public static CategoryOpResult Fail(string error) => new(false, error, null);
}
