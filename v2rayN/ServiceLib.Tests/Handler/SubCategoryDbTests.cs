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

    // SaeidN S26: category/subscription order persists in guiNDB.db
    // (Sort only), survives a fresh query and update-health writes, and
    // a move never touches category assignment or other categories.
    [Test]
    public async Task Reorder_PersistsSortOnlyAndWithinCategory()
    {
        TestDatabase.Initialize();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var catA = (await ConfigDbHandler.CreateSubCategory($"ReorderA-{suffix}")).Category!;
        var catB = (await ConfigDbHandler.CreateSubCategory($"ReorderB-{suffix}")).Category!;
        var subs = new List<SubItem>();
        try
        {
            // catB was created after catA, so it starts below it; moving
            // it up repeatedly must put it above catA in a fresh query.
            for (var i = 0; i < 10 && (await ConfigDbQuery.SubCategories())
                     .FindIndex(t => t.Id == catB.Id)
                 > (await ConfigDbQuery.SubCategories()).FindIndex(t => t.Id == catA.Id); i++)
            {
                await (await ConfigDbHandler.MoveSubCategory(catB.Id, EMove.Up)).Should().BeTrue();
            }
            var categories = await ConfigDbQuery.SubCategories();
            await (categories.FindIndex(t => t.Id == catB.Id)
                   < categories.FindIndex(t => t.Id == catA.Id)).Should().BeTrue();
            // Unknown category is a no-op, not an error.
            await (await ConfigDbHandler.MoveSubCategory("no-such-category", EMove.Up)).Should().BeFalse();

            for (var i = 1; i <= 3; i++)
            {
                var sub = new SubItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Remarks = $"reorder-{suffix}-{i}",
                    Url = "https://example.test/sub",
                    SubItemType = ESubItemType.Subscription,
                    Sort = 900_000 + i,
                };
                subs.Add(sub);
                await SQLiteHelper.Instance.InsertAsync(sub);
                await (await ConfigDbHandler.SetSubCategory(sub.Id, catA.Id)).Should().BeEqualTo(0);
            }
            await ConfigDbHandler.SetSubPinned(subs[2].Id, true);

            // Move the third sub to the top of its category.
            await (await ConfigDbHandler.MoveSubWithinCategory(subs[2].Id, EMove.Top)).Should().BeTrue();
            var ordered = (await ConfigDbQuery.SubItems())!
                .Where(t => subs.Any(u => u.Id == t.Id)).ToList();
            await string.Join(",", ordered.Select(t => t.Remarks))
                .Should().BeEqualTo($"reorder-{suffix}-3,reorder-{suffix}-1,reorder-{suffix}-2");
            // Assignment and pin survive the reorder; Sort is renumbered.
            await ordered.All(t => t.CategoryId == catA.Id).Should().BeTrue();
            await ordered[0].Pinned.Should().BeTrue();
            await (ordered[0].Sort < ordered[1].Sort && ordered[1].Sort < ordered[2].Sort).Should().BeTrue();

            // A subscription-update health write keeps the order.
            await ConfigDbHandler.SetSubUpdateHealth(subs[2].Id, true, "hash", 3, null);
            var afterUpdate = (await ConfigDbQuery.SubItems())!
                .Where(t => subs.Any(u => u.Id == t.Id)).Select(t => t.Id).ToList();
            await string.Join(",", afterUpdate)
                .Should().BeEqualTo(string.Join(",", ordered.Select(t => t.Id)));

            // Edge move is a no-op.
            await (await ConfigDbHandler.MoveSubWithinCategory(subs[2].Id, EMove.Up)).Should().BeFalse();
        }
        finally
        {
            foreach (var sub in subs)
            {
                await SQLiteHelper.Instance.DeleteAsync(sub);
            }
            await ConfigDbHandler.DeleteSubCategory(catA.Id);
            await ConfigDbHandler.DeleteSubCategory(catB.Id);
        }
    }

    // SaeidN S26: the backup zip carries category and subscription
    // order (Sort values) exactly as stored.
    [Test]
    public async Task Reorder_SurvivesBackupZipRoundTrip()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "saeidn-reorder-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guiConfigs = Path.Combine(root, "src", "guiConfigs");
            Directory.CreateDirectory(guiConfigs);
            using (var db = new SQLiteConnection(Path.Combine(guiConfigs, "guiNDB.db")))
            {
                db.CreateTable<SubItem>();
                db.CreateTable<SubCategoryItem>();
                db.CreateTable<SubCategoryMetaItem>();
                db.Insert(new SubCategoryItem { Id = "cat-a", Name = "Alpha", Sort = 20 });
                db.Insert(new SubCategoryItem { Id = "cat-b", Name = "Beta", Sort = 10, Hidden = true });
                db.Insert(new SubCategoryMetaItem { Id = "seeded", Value = "1" });
                db.Insert(new SubItem { Id = "sub-1", Remarks = "one", CategoryId = "cat-a", Sort = 30 });
                db.Insert(new SubItem { Id = "sub-2", Remarks = "two", CategoryId = "cat-a", Sort = 10 });
                db.Insert(new SubItem { Id = "sub-3", Remarks = "three", CategoryId = null, Sort = 20 });
            }

            var zip = Path.Combine(root, "backup.zip");
            await FileUtils.CreateFromDirectory(Path.Combine(root, "src"), zip).Should().BeTrue();
            var restoredDir = Path.Combine(root, "restored");
            Directory.CreateDirectory(restoredDir);
            await FileUtils.ZipExtractToFile(zip, restoredDir, "").Should().BeTrue();

            using var restored = new SQLiteConnection(Path.Combine(restoredDir, "guiNDB.db"));
            var categories = SubCategoryLogic.Ordered(restored.Table<SubCategoryItem>().ToList());
            await string.Join(",", categories.Select(t => t.Id)).Should().BeEqualTo("cat-b,cat-a");
            await categories[0].Hidden.Should().BeTrue();
            await categories[1].Hidden.Should().BeFalse();
            var subs = restored.Table<SubItem>().OrderBy(t => t.Sort).ToList();
            await string.Join(",", subs.Select(t => t.Id)).Should().BeEqualTo("sub-2,sub-3,sub-1");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    // SaeidN S26: hidden state persists in guiNDB.db, survives rename,
    // and a pre-S26 database (no Hidden column) migrates to shown.
    [Test]
    public async Task Hidden_PersistsSurvivesRenameAndMigratesOldDb()
    {
        TestDatabase.Initialize();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var created = await ConfigDbHandler.CreateSubCategory($"Hidden-{suffix}");
        var categoryId = created.Category!.Id;
        try
        {
            await created.Category.Hidden.Should().BeFalse();
            await (await ConfigDbHandler.SetSubCategoryHidden(categoryId, true)).Ok.Should().BeTrue();
            var loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Hidden.Should().BeTrue();

            // Rename must not reset the toggle.
            await (await ConfigDbHandler.RenameSubCategory(categoryId, $"Hidden-{suffix}-renamed"))
                .Ok.Should().BeTrue();
            loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Hidden.Should().BeTrue();

            await (await ConfigDbHandler.SetSubCategoryHidden(categoryId, false)).Ok.Should().BeTrue();
            loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Hidden.Should().BeFalse();
            await (await ConfigDbHandler.SetSubCategoryHidden("no-such-category", true)).Ok
                .Should().BeFalse();
        }
        finally
        {
            await ConfigDbHandler.DeleteSubCategory(categoryId);
        }

        // Pre-S26 schema: CreateTable adds Hidden, existing rows shown.
        var dbPath = Path.Combine(Path.GetTempPath(),
            "saeidn-hidden-migrate-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var db = new SQLiteConnection(dbPath);
            db.Execute("create table SubCategoryItem (Id text primary key, Name text, Sort integer)");
            db.Execute("insert into SubCategoryItem values ('old', 'Old Cat', 10)");
            db.CreateTable<SubCategoryItem>();
            var migrated = db.Table<SubCategoryItem>().First();
            await migrated.Name.Should().BeEqualTo("Old Cat");
            await migrated.Hidden.Should().BeFalse();
            migrated.Hidden = true;
            db.Update(migrated);
            await db.Table<SubCategoryItem>().First().Hidden.Should().BeTrue();
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    // SaeidN S26: collapse persists by name (meta row for
    // Uncategorized), and hiding a category collapses it too.
    [Test]
    public async Task Collapsed_PersistsAndHideCollapses()
    {
        TestDatabase.Initialize();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var name = $"Collapse-{suffix}";
        var categoryId = (await ConfigDbHandler.CreateSubCategory(name)).Category!.Id;
        try
        {
            await (await ConfigDbHandler.SetSubCategoryCollapsedByName(name, true)).Should().BeTrue();
            var loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Collapsed.Should().BeTrue();

            await (await ConfigDbHandler.SetSubCategoryCollapsedByName(name, false)).Should().BeTrue();
            loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Collapsed.Should().BeFalse();

            // Hiding collapses; showing again leaves it collapsed.
            await (await ConfigDbHandler.SetSubCategoryHidden(categoryId, true)).Ok.Should().BeTrue();
            loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Hidden.Should().BeTrue();
            await loaded.Collapsed.Should().BeTrue();
            await (await ConfigDbHandler.SetSubCategoryHidden(categoryId, false)).Ok.Should().BeTrue();
            loaded = (await ConfigDbQuery.SubCategories()).First(t => t.Id == categoryId);
            await loaded.Hidden.Should().BeFalse();
            await loaded.Collapsed.Should().BeTrue();

            // Uncategorized collapse lives in the meta table and fills
            // onto uncategorized subs; "All"/unknown names are no-ops.
            await (await ConfigDbHandler.SetSubCategoryCollapsedByName(
                SubCategoryLogic.UncategorizedName, true)).Should().BeTrue();
            var loose = new SubItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Remarks = $"loose-{suffix}",
                Url = "https://example.test/sub",
            };
            await SQLiteHelper.Instance.InsertAsync(loose);
            try
            {
                var filled = (await ConfigDbQuery.SubItems())!.First(t => t.Id == loose.Id);
                await filled.CategoryCollapsed.Should().BeTrue();
            }
            finally
            {
                await SQLiteHelper.Instance.DeleteAsync(loose);
                await ConfigDbHandler.SetSubCategoryCollapsedByName(
                    SubCategoryLogic.UncategorizedName, false);
            }
            await (await ConfigDbHandler.SetSubCategoryCollapsedByName("", true)).Should().BeFalse();
            await (await ConfigDbHandler.SetSubCategoryCollapsedByName("no-such", true)).Should().BeFalse();
        }
        finally
        {
            await ConfigDbHandler.DeleteSubCategory(categoryId);
        }
    }
}
