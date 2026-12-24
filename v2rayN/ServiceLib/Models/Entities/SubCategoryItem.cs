namespace ServiceLib.Models.Entities;

// SaeidN S25: user-named subscription categories ("Cloudflare Subs",
// "My Host", ...). Stored in guiNDB.db so backup/restore (a zip of the
// whole guiConfigs folder) carries them, and a script can pre-categorize
// a backup by writing these tables directly:
//
//   SubCategoryItem(Id TEXT PK, Name TEXT, Sort INTEGER)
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
}

// SaeidN S25: tiny key/value table for category state that must travel
// with guiNDB.db (currently only the seed-once marker, see above).
public class SubCategoryMetaItem
{
    [PrimaryKey]
    public string Id { get; set; }

    public string? Value { get; set; }
}
