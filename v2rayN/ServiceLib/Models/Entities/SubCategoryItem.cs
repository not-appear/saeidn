namespace ServiceLib.Models.Entities;

// SaeidN S25: user-named subscription categories ("Cloudflare Subs",
// "My Host", ...). Stored in guiNDB.db so backup/restore (a zip of the
// whole guiConfigs folder) carries them, and a script can pre-categorize
// a backup by writing these tables directly:
//
//   SubCategoryItem(Id TEXT PK, Name TEXT, Sort INTEGER, Hidden INTEGER, Collapsed INTEGER)
//       Hidden=1 (S26): the category's subscriptions are not shown in
//       the main window's top group selector (pinned chips included);
//       they stay fully visible/manageable in subscription settings,
//       and an active config in a hidden category keeps working.
//   SubItem.CategoryId TEXT  -> SubCategoryItem.Id, NULL/'' = uncategorized
//   SubCategoryMetaItem(Id TEXT PK, Value TEXT)
//       row ('seeded','1') = the preset categories were seeded once;
//       deleting a preset must not resurrect it, so seeding only runs
//       while this row is absent.
//
// Ids are opaque strings: the presets use the deterministic ids in
// SubCategoryLogic.Presets, user/script-created categories may use any
// unique id (GUIDs for categories created in the app). Display order is
// Sort, then Name. Renaming keeps the Id, so assignments survive it.
public class SubCategoryItem
{
    [PrimaryKey]
    public string Id { get; set; }

    public string Name { get; set; }

    public int Sort { get; set; }

    // SaeidN S26: show/hide toggle beside the category name. Stored in
    // guiNDB.db, so backup/restore carries it; CreateTable adds the
    // column (default shown) to a pre-S26 database.
    public bool Hidden { get; set; }

    // SaeidN S26: the category section is collapsed in the grouped
    // lists. Persisted so closing a category survives leaving the
    // menu and restarting the app; hiding a category also collapses
    // it (its subs then stay folded in subscription settings too,
    // expandable by hand, until shown again). Uncategorized has no
    // row, so its collapsed state is the SubCategoryMetaItem row
    // 'uncategorized-collapsed'.
    public bool Collapsed { get; set; }
}

// SaeidN S25: tiny key/value table for category state that must travel
// with guiNDB.db (currently only the seed-once marker, see above).
public class SubCategoryMetaItem
{
    [PrimaryKey]
    public string Id { get; set; }

    public string? Value { get; set; }
}
