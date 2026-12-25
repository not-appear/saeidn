namespace ServiceLib.Services.SpeedTest;

// SaeidN S32: speed-test history in guiNDB.db (backup/restore carries
// it, like delay results). CreateTable runs before every operation so
// a restored pre-S32 backup gains the table instead of erroring.
public static class SpeedTestHistoryStore
{
    public static void EnsureTable()
    {
        try
        {
            SQLiteHelper.Instance.CreateTable<SpeedTestHistoryItem>();
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestHistoryStore), ex);
        }
    }

    public static async Task AddAsync(SpeedTestHistoryItem row)
    {
        EnsureTable();
        await SQLiteHelper.Instance.InsertAsync(row);
    }

    public static async Task<List<SpeedTestHistoryItem>> AllAsync(int limit = 1000)
    {
        EnsureTable();
        return await SQLiteHelper.Instance.TableAsync<SpeedTestHistoryItem>()
            .OrderByDescending(t => t.TestedAt)
            .Take(limit)
            .ToListAsync();
    }

    // SaeidN S33: configs that have any speed-test history (the
    // "Speed" mark in the main list + its context-menu history).
    public static async Task<HashSet<string>> TestedIndexIdsAsync()
    {
        EnsureTable();
        var rows = await SQLiteHelper.Instance.TableAsync<SpeedTestHistoryItem>()
            .ToListAsync();
        return rows.Select(t => t.IndexId)
            .Where(t => t.IsNotEmpty()).ToHashSet();
    }

    public static async Task DeleteAsync(SpeedTestHistoryItem row)
    {
        EnsureTable();
        await SQLiteHelper.Instance.DeleteAsync(row);
    }

    public static async Task ClearAsync()
    {
        EnsureTable();
        await SQLiteHelper.Instance.ExecuteAsync("delete from SpeedTestHistoryItem");
    }
}
