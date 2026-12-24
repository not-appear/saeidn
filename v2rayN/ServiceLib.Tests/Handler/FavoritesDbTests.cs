using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

// SaeidN S28: Favorites storage in guiNDB.db —
//   ProfileItem.IsFavorite INTEGER (1 = starred)
// The virtual group is a view over that column; the star survives
// subscription update (identity carry-over), backup/restore and edit,
// and deleting a subscription removes its favorites with its profiles.
[NotInParallel]
public class FavoritesDbTests
{
    private const string Uuid = "5783a3e7-e373-51cd-8642-c83782b807c5";

    private static void Setup()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
    }

    private static async Task RemoveProfiles(string subId)
    {
        foreach (var profile in await ConfigDbQuery.ProfileItems(subId) ?? [])
        {
            await SQLiteHelper.Instance.DeleteAsync(profile);
        }
    }

    private static string Link(string remarks, string address = "example.com", int port = 443)
        => $"vless://{Uuid}@{address}:{port}?encryption=none&security=tls&type=tcp#{remarks}";

    [Test]
    public async Task StarToggle_VirtualGroupQueryAndCounts()
    {
        Setup();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var subId = $"fav-{suffix}";
        try
        {
            await (await ConfigDbHandler.AddBatchServers(
                string.Join("\n", Link($"a-{suffix}"), Link($"b-{suffix}", "b.example.com")),
                subId, true)).Should().BeEqualTo(2);
            var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];
            var a = profiles.First(t => t.Remarks == $"a-{suffix}");

            await (await ConfigDbHandler.SetProfileFavorite(a.IndexId, true)).Should().BeEqualTo(0);

            // The virtual group sees it; it also stays in its own group.
            var favorites = await ConfigDbQuery.ProfileItems(FavoritesLogic.GroupId) ?? [];
            await favorites.Any(t => t.IndexId == a.IndexId).Should().BeTrue();
            await (await ConfigDbQuery.ProfileItems(subId))!
                .Any(t => t.IndexId == a.IndexId && t.IsFavorite).Should().BeTrue();

            var models = await ConfigDbQuery.ProfileModels(FavoritesLogic.GroupId, string.Empty) ?? [];
            await models.Any(t => t.IndexId == a.IndexId && t.IsFavorite).Should().BeTrue();

            var groupItems = new List<SubItem>
            {
                new() { Remarks = "All" },
                FavoritesLogic.CreateGroupItem(),
                new() { Id = subId, Remarks = "sub" },
            };
            await ConfigDbQuery.FillServerCounts(groupItems);
            await groupItems[1].ServerCount.Should().BeEqualTo(
                await ConfigDbQuery.FavoritesCount());
            await (groupItems[1].ServerCount >= 1).Should().BeTrue();
            await groupItems[2].ServerCount.Should().BeEqualTo(2);

            // Unstar: gone from Favorites, still in its group.
            await (await ConfigDbHandler.SetProfileFavorite(a.IndexId, false)).Should().BeEqualTo(0);
            favorites = await ConfigDbQuery.ProfileItems(FavoritesLogic.GroupId) ?? [];
            await favorites.Any(t => t.IndexId == a.IndexId).Should().BeFalse();
            await (await ConfigDbQuery.ProfileItems(subId))!.Count.Should().BeEqualTo(2);
        }
        finally
        {
            await RemoveProfiles(subId);
        }
    }

    [Test]
    public async Task SubscriptionUpdate_CarriesStarToReplacement()
    {
        Setup();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var subId = $"fav-{suffix}";
        try
        {
            await ConfigDbHandler.AddBatchServers(
                string.Join("\n",
                    Link($"keep-{suffix}"),
                    Link($"rename-{suffix}", "r.example.com"),
                    Link($"gone-{suffix}", "g.example.com")),
                subId, true);
            var before = await ConfigDbQuery.ProfileItems(subId) ?? [];
            foreach (var profile in before)
            {
                await ConfigDbHandler.SetProfileFavorite(profile.IndexId, true);
            }
            var oldIds = before.Select(t => t.IndexId).ToHashSet();

            // Update: keep = same node, rename = same server new name,
            // gone = dropped by the provider, new = unstarred arrival.
            await ConfigDbHandler.AddBatchServers(
                string.Join("\n",
                    Link($"keep-{suffix}"),
                    Link($"renamed-{suffix}", "r.example.com"),
                    Link($"new-{suffix}", "n.example.com")),
                subId, true);

            var after = await ConfigDbQuery.ProfileItems(subId) ?? [];
            await after.Count.Should().BeEqualTo(3);
            await after.All(t => !oldIds.Contains(t.IndexId)).Should().BeTrue();
            await after.First(t => t.Remarks == $"keep-{suffix}").IsFavorite.Should().BeTrue();
            await after.First(t => t.Remarks == $"renamed-{suffix}").IsFavorite.Should().BeTrue();
            await after.First(t => t.Remarks == $"new-{suffix}").IsFavorite.Should().BeFalse();
        }
        finally
        {
            await RemoveProfiles(subId);
        }
    }

    [Test]
    public async Task DeleteSubscription_RemovesItsFavorites()
    {
        Setup();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sub = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = $"fav-del-{suffix}",
            Url = "https://example.test/sub",
            SubItemType = ESubItemType.Subscription,
        };
        try
        {
            await SQLiteHelper.Instance.InsertAsync(sub);
            await ConfigDbHandler.AddBatchServers(Link($"x-{suffix}"), sub.Id, true);
            var profile = (await ConfigDbQuery.ProfileItems(sub.Id))!.First();
            await ConfigDbHandler.SetProfileFavorite(profile.IndexId, true);
            await (await ConfigDbQuery.ProfileItems(FavoritesLogic.GroupId))!
                .Any(t => t.IndexId == profile.IndexId).Should().BeTrue();

            await ConfigDbHandler.DeleteSubItem(sub.Id);

            await (await ConfigDbQuery.ProfileItems(FavoritesLogic.GroupId))!
                .Any(t => t.IndexId == profile.IndexId).Should().BeFalse();
            await (await ConfigDbQuery.GetProfileItem(profile.IndexId) == null).Should().BeTrue();
        }
        finally
        {
            await RemoveProfiles(sub.Id);
            await SQLiteHelper.Instance.DeleteAsync(sub);
        }
    }

    [Test]
    public async Task MoveToFavorites_StarsWithoutMoving_CloneStartsUnstarred()
    {
        Setup();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var subId = $"fav-{suffix}";
        try
        {
            await ConfigDbHandler.AddBatchServers(Link($"m-{suffix}"), subId, true);
            var profile = (await ConfigDbQuery.ProfileItems(subId))!.First();

            await (await ConfigDbHandler.MoveToGroup([profile], FavoritesLogic.GroupId))
                .Should().BeEqualTo(0);
            var stored = await ConfigDbQuery.GetProfileItem(profile.IndexId);
            await stored!.IsFavorite.Should().BeTrue();
            await stored.Subid.Should().BeEqualTo(subId);

            await ConfigDbHandler.CopyServer([stored]);
            var all = await ConfigDbQuery.ProfileItems(subId) ?? [];
            var clone = all.First(t => t.Remarks == $"m-{suffix}-clone");
            await clone.IsFavorite.Should().BeFalse();
        }
        finally
        {
            await RemoveProfiles(subId);
        }
    }

    [Test]
    public async Task ImportWhileFavoritesSelected_StarsNewConfigsUngrouped()
    {
        Setup();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        List<ProfileItem> imported = [];
        try
        {
            var count = await ConfigDbHandler.AddBatchServers(
                Link($"imp-{suffix}", "imp.example.com"), FavoritesLogic.GroupId, false);
            await count.Should().BeEqualTo(1);
            imported = (await ConfigDbQuery.ProfileItems(FavoritesLogic.GroupId) ?? [])
                .Where(t => t.Remarks == $"imp-{suffix}").ToList();
            await imported.Count.Should().BeEqualTo(1);
            await imported[0].IsFavorite.Should().BeTrue();
            await (imported[0].Subid.IsNullOrEmpty()).Should().BeTrue();
        }
        finally
        {
            foreach (var profile in imported)
            {
                await SQLiteHelper.Instance.DeleteAsync(profile);
            }
        }
    }

    [Test]
    public async Task Favorites_SurviveBackupZipAndOldDbMigrates()
    {
        // Backup zip carries guiNDB.db; IsFavorite rides along. This is
        // also the exact format a converter writes per profile.
        var root = Path.Combine(Path.GetTempPath(),
            "saeidn-favorites-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guiConfigs = Path.Combine(root, "src", "guiConfigs");
            Directory.CreateDirectory(guiConfigs);
            using (var db = new SQLiteConnection(Path.Combine(guiConfigs, "guiNDB.db")))
            {
                db.CreateTable<ProfileItem>();
                db.Insert(new ProfileItem
                {
                    IndexId = "p1", Remarks = "starred", Address = "example.com",
                    Port = 443, Subid = "sub-1", IsFavorite = true,
                });
                db.Insert(new ProfileItem
                {
                    IndexId = "p2", Remarks = "plain", Address = "example.com",
                    Port = 443, Subid = "sub-1", IsFavorite = false,
                });
            }
            var zip = Path.Combine(root, "backup.zip");
            await FileUtils.CreateFromDirectory(Path.Combine(root, "src"), zip).Should().BeTrue();
            var restoredDir = Path.Combine(root, "restored");
            Directory.CreateDirectory(restoredDir);
            await FileUtils.ZipExtractToFile(zip, restoredDir, "").Should().BeTrue();

            using var restored = new SQLiteConnection(Path.Combine(restoredDir, "guiNDB.db"));
            var profiles = restored.Table<ProfileItem>().OrderBy(t => t.IndexId).ToList();
            await profiles[0].IsFavorite.Should().BeTrue();
            await profiles[1].IsFavorite.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }

        // Pre-S28 schema: CreateTable adds IsFavorite, existing rows unstarred.
        var dbPath = Path.Combine(Path.GetTempPath(),
            "saeidn-favorites-migrate-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var db = new SQLiteConnection(dbPath);
            db.Execute("create table ProfileItem (IndexId text primary key, Remarks text, Address text, Port integer, Subid text)");
            db.Execute("insert into ProfileItem values ('old', 'Old', 'example.com', 443, 'sub-1')");
            db.CreateTable<ProfileItem>();
            var migrated = db.Table<ProfileItem>().First();
            await migrated.Remarks.Should().BeEqualTo("Old");
            await migrated.IsFavorite.Should().BeFalse();
            migrated.IsFavorite = true;
            db.Update(migrated);
            await db.Table<ProfileItem>().First().IsFavorite.Should().BeTrue();
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }
}
