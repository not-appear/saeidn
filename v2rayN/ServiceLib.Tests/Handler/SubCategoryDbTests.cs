namespace ServiceLib.Tests.Handler;

// SaeidN S25: category storage in guiNDB.db — CRUD, assignment
// persistence across edit/update round-trips, seed-once presets, and
// the backup zip carrying the tables (script-writable format).
[NotInParallel]
public class SubCategoryDbTests
{
    [Test]
    public async Task CrudAssignRenameDelete_PersistsAndNeverDeletesSubs()
    {
        TestDatabase.Initialize();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var name = $"Cat-{suffix}";
        var sub = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = $"sub-{suffix}",
            Url = "https://example.test/sub",
            SubItemType = ESubItemType.Subscription,
        };
        string? categoryId = null;
        try
        {
            await SQLiteHelper.Instance.InsertAsync(sub);

            var created = await ConfigDbHandler.CreateSubCategory($"  {name}  ");
            await created.Ok.Should().BeTrue();
            categoryId = created.Category!.Id;
            await created.Category.Name.Should().BeEqualTo(name);

            // Duplicate (any case) and reserved names are rejected.
            await (await ConfigDbHandler.CreateSubCategory(name.ToLowerInvariant())).Ok.Should().BeFalse();
            await (await ConfigDbHandler.CreateSubCategory("Uncategorized")).Ok.Should().BeFalse();

            // Assign; display name resolves on query.
            await (await ConfigDbHandler.SetSubCategory(sub.Id, categoryId)).Should().BeEqualTo(0);
            var loaded = await ConfigDbQuery.GetSubItem(sub.Id);
            await loaded!.CategoryId.Should().BeEqualTo(categoryId);
            await loaded.CategoryName.Should().BeEqualTo(name);

            // An edit/save round-trip with a stale item (no category)
            // must not wipe the assignment.
            loaded.CategoryId = null;
            loaded.Remarks = $"sub-{suffix}-edited";
            await (await ConfigDbHandler.AddSubItem(loaded)).Should().BeEqualTo(0);
            await (await ConfigDbQuery.GetSubItem(sub.Id))!.CategoryId.Should().BeEqualTo(categoryId);

            // Subscription-update health writes keep it too.
            await ConfigDbHandler.SetSubUpdateHealth(sub.Id, true, "hash", 3, null);
            await (await ConfigDbQuery.GetSubItem(sub.Id))!.CategoryId.Should().BeEqualTo(categoryId);

            // Assigning to a missing category fails, changing nothing.
            await (await ConfigDbHandler.SetSubCategory(sub.Id, "no-such-category")).Should().BeEqualTo(-1);
            await (await ConfigDbQuery.GetSubItem(sub.Id))!.CategoryId.Should().BeEqualTo(categoryId);

            // Rename keeps the assignment (same id).
            var renamed = await ConfigDbHandler.RenameSubCategory(categoryId, $"{name}-renamed");
            await renamed.Ok.Should().BeTrue();
            await (await ConfigDbQuery.GetSubItem(sub.Id))!.CategoryName
                .Should().BeEqualTo($"{name}-renamed");

            // GetOrCreate reuses by name instead of duplicating.
            var reused = await ConfigDbHandler.GetOrCreateSubCategory($"{name}-renamed");
            await reused.Category!.Id.Should().BeEqualTo(categoryId);

            // Delete: sub becomes uncategorized, sub itself survives.
            await (await ConfigDbHandler.DeleteSubCategory(categoryId)).Ok.Should().BeTrue();
            categoryId = null;
            var after = await ConfigDbQuery.GetSubItem(sub.Id);
            await (after != null).Should().BeTrue();
            await (after!.CategoryId.IsNullOrEmpty()).Should().BeTrue();
            await after.CategoryName.Should().BeEqualTo(SubCategoryLogic.UncategorizedName);
        }
        finally
        {
            if (categoryId != null)
            {
                await ConfigDbHandler.DeleteSubCategory(categoryId);
            }
            await SQLiteHelper.Instance.DeleteAsync(sub);
        }
    }

    [Test]
    public async Task SeedOnce_PresetsAppearAndDeletedPresetNeverResurrects()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        try
        {
            // Start from a pre-S25 state: no presets, no seed marker.
            foreach (var preset in SubCategoryLogic.Presets)
            {
                await db.ExecuteAsync("delete from SubCategoryItem where Id = ?", preset.Id);
            }
            await db.ExecuteAsync(
                "delete from SubCategoryMetaItem where Id = ?", SubCategoryLogic.SeededMetaId);
            ConfigDbHandler.ResetSubCategorySeedCheck();
            await ConfigDbHandler.EnsureSubCategoriesSeeded();

            var seeded = await ConfigDbQuery.SubCategories();
            foreach (var preset in SubCategoryLogic.Presets)
            {
                await seeded.Any(t => t.Id == preset.Id && t.Name == preset.Name).Should().BeTrue();
            }

            // Delete one preset, run seeding again: it stays deleted.
            await (await ConfigDbHandler.DeleteSubCategory(SubCategoryLogic.Presets[0].Id))
                .Ok.Should().BeTrue();
            ConfigDbHandler.ResetSubCategorySeedCheck();
            await ConfigDbHandler.EnsureSubCategoriesSeeded();
            var after = await ConfigDbQuery.SubCategories();
            await after.Any(t => t.Id == SubCategoryLogic.Presets[0].Id).Should().BeFalse();
        }
        finally
        {
            // Leave the shared test DB in the normal seeded state.
            foreach (var preset in SubCategoryLogic.Presets)
            {
                await db.ExecuteAsync("delete from SubCategoryItem where Id = ?", preset.Id);
            }
            await db.ExecuteAsync(
                "delete from SubCategoryMetaItem where Id = ?", SubCategoryLogic.SeededMetaId);
            ConfigDbHandler.ResetSubCategorySeedCheck();
            await ConfigDbHandler.EnsureSubCategoriesSeeded();
        }
    }

    [Test]
    public async Task Categories_SurviveBackupZipRoundTrip()
    {
        // Mirror BackupAndRestoreViewModel: the whole guiConfigs folder
        // is zipped, guiNDB.db inside it. This is also the exact format
        // a script writes to pre-categorize a backup:
        //   SubCategoryItem(Id, Name, Sort)
        //   SubItem.CategoryId -> SubCategoryItem.Id (null = none)
        //   SubCategoryMetaItem('seeded','1')
        var root = Path.Combine(Path.GetTempPath(),
            "saeidn-categories-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guiConfigs = Path.Combine(root, "src", "guiConfigs");
            Directory.CreateDirectory(guiConfigs);
            var dbPath = Path.Combine(guiConfigs, "guiNDB.db");
            using (var db = new SQLiteConnection(dbPath))
            {
                db.CreateTable<SubItem>();
                db.CreateTable<SubCategoryItem>();
                db.CreateTable<SubCategoryMetaItem>();
                db.Insert(new SubCategoryItem
                {
                    Id = "saeidn-cat-cloudflare-subs",
                    Name = "Cloudflare Subs",
                    Sort = 10,
                });
                db.Insert(new SubCategoryMetaItem { Id = "seeded", Value = "1" });
                db.Insert(new SubItem
                {
                    Id = "sub-1",
                    Remarks = "cf sub",
                    Url = "https://example.test/sub",
                    CategoryId = "saeidn-cat-cloudflare-subs",
                });
                db.Insert(new SubItem { Id = "sub-2", Remarks = "loose", CategoryId = null });
            }

            var zip = Path.Combine(root, "backup.zip");
            await FileUtils.CreateFromDirectory(Path.Combine(root, "src"), zip).Should().BeTrue();
            var restoredDir = Path.Combine(root, "restored");
            Directory.CreateDirectory(restoredDir);
            await FileUtils.ZipExtractToFile(zip, restoredDir, "").Should().BeTrue();

            // Restore extracts flat into the config dir (entry name only).
            using var restored = new SQLiteConnection(Path.Combine(restoredDir, "guiNDB.db"));
            var categories = restored.Table<SubCategoryItem>().ToList();
            await categories.Count.Should().BeEqualTo(1);
            await categories[0].Name.Should().BeEqualTo("Cloudflare Subs");
            var subs = restored.Table<SubItem>().OrderBy(t => t.Id).ToList();
            await subs[0].CategoryId.Should().BeEqualTo("saeidn-cat-cloudflare-subs");
            await (subs[1].CategoryId == null).Should().BeTrue();
            await restored.Table<SubCategoryMetaItem>().First().Value.Should().BeEqualTo("1");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
