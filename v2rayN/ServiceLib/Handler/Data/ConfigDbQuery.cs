namespace ServiceLib.Handler.Data;

public class ConfigDbQuery
{
    public static async Task<List<SubItem>?> SubItems()
    {
        var items = await SQLiteHelper.Instance.TableAsync<SubItem>().OrderBy(t => t.Sort).ToListAsync();
        await FillCategoryDisplay(items);
        return items;
    }

    public static async Task<List<SubItem>?> SubscriptionSubItems()
    {
        var items = await SQLiteHelper.Instance.TableAsync<SubItem>()
            .Where(t => t.SubItemType == ESubItemType.Subscription)
            .OrderBy(t => t.Sort)
            .ToListAsync();
        await FillCategoryDisplay(items);
        return items;
    }

    // SaeidN S25: all user categories in display order. Ensures the
    // preset categories are seeded once (first run / restored backup
    // without them), so every list that shows categories sees them.
    public static async Task<List<SubCategoryItem>> SubCategories()
    {
        await ConfigDbHandler.EnsureSubCategoriesSeeded();
        var items = await SQLiteHelper.Instance.TableAsync<SubCategoryItem>().ToListAsync();
        return SubCategoryLogic.Ordered(items);
    }

    // SaeidN S25: fill CategoryName/CategorySort for grouping. A missing
    // category table (backup from before S25, converter-made DB) must
    // never break the subscription list: everything just reads as
    // uncategorized until InitApp creates the tables.
    public static async Task FillCategoryDisplay(List<SubItem>? items)
    {
        if (items is not { Count: > 0 })
        {
            return;
        }
        try
        {
            var categories = await SubCategories();
            // SaeidN S26: uncategorized section's persisted collapse.
            var meta = await SQLiteHelper.Instance.TableAsync<SubCategoryMetaItem>()
                .FirstOrDefaultAsync(t => t.Id == SubCategoryLogic.UncategorizedCollapsedMetaId);
            SubCategoryLogic.FillDisplay(items, categories, meta?.Value == "1");
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(FillCategoryDisplay), ex);
            SubCategoryLogic.FillDisplay(items, []);
        }
    }

    // SaeidN S7: capped profile sample for diagnostics family probes.
    // At most 60 rows per family leave the database, however many profiles
    // exist (10k+), so opening diagnostics never loads the whole table.
    public static async Task<List<ProfileItem>> DiagnosticsProfileSample()
    {
        var result = new List<ProfileItem>();
        result.AddRange(await SQLiteHelper.Instance.TableAsync<ProfileItem>()
            .Where(t => t.ConfigType == EConfigType.VLESS && t.StreamSecurity == Global.StreamSecurityReality)
            .Take(60).ToListAsync());
        result.AddRange(await SQLiteHelper.Instance.TableAsync<ProfileItem>()
            .Where(t => t.ConfigType == EConfigType.Hysteria2).Take(60).ToListAsync());
        result.AddRange(await SQLiteHelper.Instance.TableAsync<ProfileItem>()
            .Where(t => t.ConfigType == EConfigType.TUIC).Take(60).ToListAsync());
        result.AddRange(await SQLiteHelper.Instance.TableAsync<ProfileItem>()
            .Where(t => t.ConfigType == EConfigType.WireGuard).Take(60).ToListAsync());
        return result;
    }

    // SaeidN: server count per subscription group, for the group selector dropdown.
    public static async Task<List<SubProfileCount>> ProfileCountBySub()
    {
        return await SQLiteHelper.Instance.QueryAsync<SubProfileCount>(
            "select Subid, count(*) as Count from ProfileItem group by Subid");
    }

    // SaeidN S28: starred configs, for the virtual Favorites group count.
    public static async Task<int> FavoritesCount()
    {
        try
        {
            return await SQLiteHelper.Instance.TableAsync<ProfileItem>()
                .CountAsync(t => t.IsFavorite);
        }
        catch
        {
            return 0;
        }
    }

    // SaeidN: fill SubItem.ServerCount in place; the synthetic "all
    // groups" entry (empty id) gets the total and the synthetic
    // Favorites entry (S28) the starred count. Decoration only.
    public static async Task FillServerCounts(List<SubItem> subItems)
    {
        try
        {
            var counts = await ProfileCountBySub();
            var bySub = counts.ToDictionary(t => t.Subid ?? string.Empty, t => t.Count);
            foreach (var item in subItems)
            {
                item.ServerCount = item.Id.IsNotEmpty() && bySub.TryGetValue(item.Id, out var count) ? count : 0;
            }
            foreach (var item in subItems)
            {
                if (item.Id.IsNullOrEmpty())
                {
                    item.ServerCount = counts.Sum(t => t.Count);
                }
                else if (FavoritesLogic.IsFavoritesGroup(item.Id))
                {
                    item.ServerCount = await FavoritesCount();
                }
            }
        }
        catch
        {
            // the selector works without counts
        }
    }

    public static async Task<SubItem?> GetSubItem(string? subid)
    {
        var item = await SQLiteHelper.Instance.TableAsync<SubItem>().FirstOrDefaultAsync(t => t.Id == subid);
        if (item != null)
        {
            await FillCategoryDisplay([item]);
        }
        return item;
    }

    public static async Task<List<ProfileItem>?> ProfileItems(string subid)
    {
        if (subid.IsNullOrEmpty())
        {
            return await SQLiteHelper.Instance.TableAsync<ProfileItem>().ToListAsync();
        }
        // SaeidN S28: the virtual Favorites group — starred configs from
        // every subscription. Centralizing it here makes smart select,
        // policy-group children, dedup/sort/remove-invalid and Keep Best
        // operate on the favorites when that group is selected, exactly
        // as the empty-id "All" group operates on everything.
        if (FavoritesLogic.IsFavoritesGroup(subid))
        {
            return await SQLiteHelper.Instance.TableAsync<ProfileItem>().Where(t => t.IsFavorite).ToListAsync();
        }
        return await SQLiteHelper.Instance.TableAsync<ProfileItem>().Where(t => t.Subid == subid).ToListAsync();
    }

    public static async Task<List<string>?> ProfileItemIndexes(string subid)
    {
        return (await ProfileItems(subid))?.Select(t => t.IndexId)?.ToList();
    }

    public static async Task<List<ProfileItemModel>?> ProfileModels(string subid, string filter)
    {
        var sql = @"select a.IndexId
                           ,a.ConfigType
                           ,a.Remarks
                           ,a.Address
                           ,a.Port
                           ,a.Network
                           ,a.StreamSecurity
                           ,a.Subid
                           ,a.IsFavorite
                           ,a.DialMode
                           ,b.remarks as subRemarks
                        from ProfileItem a
                        left join SubItem b on a.subid = b.id
                        where 1=1 ";
        var args = new List<object>();
        // SaeidN S28: Favorites is a view over IsFavorite, not a Subid.
        if (FavoritesLogic.IsFavoritesGroup(subid))
        {
            sql += " and a.IsFavorite = 1 ";
        }
        else if (subid.IsNotEmpty())
        {
            sql += " and a.subid = ?";
            args.Add(subid);
        }
        if (filter.IsNotEmpty())
        {
            var likePattern = $"%{filter}%";
            sql += " and (a.remarks like ? or a.address like ?) ";
            args.Add(likePattern);
            args.Add(likePattern);
        }

        return await SQLiteHelper.Instance.QueryAsync<ProfileItemModel>(sql, args.ToArray());
    }

    public static async Task<ProfileItem?> GetProfileItem(string indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return null;
        }
        return await SQLiteHelper.Instance.TableAsync<ProfileItem>().FirstOrDefaultAsync(it => it.IndexId == indexId);
    }

    public static async Task<List<ProfileItem>> GetProfileItemsByIndexIds(IEnumerable<string> indexIds)
    {
        var ids = indexIds.Where(id => !id.IsNullOrEmpty()).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        if (ids.Count <= Global.SqliteMaxBatchSize)
        {
            return await SQLiteHelper.Instance.TableAsync<ProfileItem>()
                .Where(it => ids.Contains(it.IndexId))
                .ToListAsync();
        }

        var items = new List<ProfileItem>();
        for (var size = 0; size < ids.Count; size += Global.SqliteMaxBatchSize)
        {
            var chunk = ids.Skip(size).Take(Global.SqliteMaxBatchSize).ToList();
            var chunkItems = await SQLiteHelper.Instance.TableAsync<ProfileItem>()
                .Where(it => chunk.Contains(it.IndexId))
                .ToListAsync();

            items.AddRange(chunkItems);
        }

        return items;
    }

    public static async Task<Dictionary<string, ProfileItem>> GetProfileItemsByIndexIdsAsMap(IEnumerable<string> indexIds)
    {
        var items = await GetProfileItemsByIndexIds(indexIds);
        return items.ToDictionary(it => it.IndexId);
    }

    public static async Task<List<ProfileItem>> GetProfileItemsOrderedByIndexIds(IEnumerable<string> indexIds)
    {
        var ids = indexIds.Where(id => !id.IsNullOrEmpty()).Distinct().ToList();
        var items = await GetProfileItemsByIndexIds(ids);
        var itemMap = items.ToDictionary(it => it.IndexId);

        return ids.Select(itemMap.GetValueOrDefault)
            .Where(item => item != null)
            .ToList();
    }

    public static async Task<ProfileItem?> GetProfileItemViaRemarks(string? remarks)
    {
        if (remarks.IsNullOrEmpty())
        {
            return null;
        }
        return await SQLiteHelper.Instance.TableAsync<ProfileItem>().FirstOrDefaultAsync(it => it.Remarks == remarks);
    }

    /// <summary>
    /// PattN: every profile named <paramref name="name" />, the names told apart without the spaces around them, as the
    /// lists that offer them show them, exactly and case by case (PattNG ByName). A reference by name, such as the
    /// exit-node of an Aether profile, can so tell a name no profile has from one several have, where
    /// <see cref="GetProfileItemViaRemarks" /> gives the first of them. None for a blank name.
    /// </summary>
    public static async Task<List<ProfileItem>> GetProfileItemsViaRemarksAsync(string? name)
    {
        var wanted = KotlinText.TrimOrNull(name) ?? string.Empty;
        if (wanted.Length == 0)
        {
            return [];
        }
        // The query only narrows the rows down to names that hold the wanted one; the match itself is made here.
        var candidates = await SQLiteHelper.Instance.TableAsync<ProfileItem>()
            .Where(it => it.Remarks.Contains(wanted))
            .ToListAsync();
        return candidates.Where(it => KotlinText.Trim(it.Remarks ?? string.Empty) == wanted).ToList();
    }

    public static async Task<List<RoutingItem>?> RoutingItems()
    {
        return await SQLiteHelper.Instance.TableAsync<RoutingItem>().OrderBy(t => t.Sort).ToListAsync();
    }

    public static async Task<RoutingItem?> GetRoutingItem(string id)
    {
        return await SQLiteHelper.Instance.TableAsync<RoutingItem>().FirstOrDefaultAsync(it => it.Id == id);
    }

    public static async Task<List<DNSItem>?> DNSItems()
    {
        return await SQLiteHelper.Instance.TableAsync<DNSItem>().ToListAsync();
    }

    public static async Task<DNSItem?> GetDNSItem(ECoreType eCoreType)
    {
        return await SQLiteHelper.Instance.TableAsync<DNSItem>().FirstOrDefaultAsync(it => it.CoreType == eCoreType);
    }

    public static async Task<List<FullConfigTemplateItem>?> FullConfigTemplateItem()
    {
        return await SQLiteHelper.Instance.TableAsync<FullConfigTemplateItem>().ToListAsync();
    }

    public static async Task<FullConfigTemplateItem?> GetFullConfigTemplateItem(ECoreType eCoreType)
    {
        return await SQLiteHelper.Instance.TableAsync<FullConfigTemplateItem>().FirstOrDefaultAsync(it => it.CoreType == eCoreType);
    }
}
