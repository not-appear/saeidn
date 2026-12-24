namespace ServiceLib.Services.Favorites;

// SaeidN S28: Favorites — starred configs in a virtual group at the top
// of the main group dropdown, next to "All". A starred config does not
// move: it keeps its subscription (ProfileItem.Subid) and the Favorites
// group is only a view over ProfileItem.IsFavorite = 1, so connect,
// delay test, edit, remove etc. work from Favorites exactly as from the
// home group (everything is keyed by IndexId).
//
// Storage (script/converter-writable, travels in the backup zip):
//   ProfileItem.IsFavorite INTEGER  (1 = starred, 0/NULL = not)
// in guiNDB.db. There is no Favorites subscription row: the group is the
// synthetic SubItem below (id GroupId), never stored. A phone<->PC
// converter carries favorites by copying that one column per profile.
//
// Subscription update replaces a sub's profiles with new IndexIds, so
// the star is carried to the replacement profile by identity matching
// (MatchCarryOver), scoped to the same subscription. Deleting a
// subscription deletes its profiles, favorites included — no orphan
// favorite rows can exist because the flag lives on the profile itself.
public static class FavoritesLogic
{
    // Synthetic group id. Real subscription ids are GUIDs (or converter
    // ids), so this cannot collide with a stored SubItem. It is saved in
    // guiNConfig.json as SubIndexId while Favorites is selected, like any
    // group id; every query path treats it as the virtual group.
    public const string GroupId = "saeidn-favorites";

    public const string GroupName = "★ Favorites";

    public const string EmptyStateText =
        "No favorites yet — click ☆ beside a config in any group to add it here.";

    public static bool IsFavoritesGroup(string? subId) => subId == GroupId;

    /// <summary>
    /// SaeidN S29: star button beside the search/filter box. The
    /// Favorites group sits in the dropdown among ~190 subscriptions,
    /// so the button toggles straight into it and back:
    ///   - not in Favorites -> the Favorites group;
    ///   - in Favorites -> the group that was selected before entering
    ///     Favorites (<paramref name="previousId"/>; null/empty is the
    ///     synthetic "All" group), when it still exists;
    ///   - in Favorites with no remembered group, or the remembered
    ///     subscription has been deleted since -> "All" (null).
    /// </summary>
    public static string? ResolveToggleTargetId(
        string? currentId,
        string? previousId,
        bool hasPrevious,
        IEnumerable<string?> existingIds)
    {
        if (!IsFavoritesGroup(currentId))
        {
            return GroupId;
        }
        if (hasPrevious
            && existingIds.Any(id => NormalizeGroupId(id) == NormalizeGroupId(previousId)))
        {
            return previousId;
        }
        return null;
    }

    // "All" is stored with a null id in some paths and an empty id in
    // others; both mean the same synthetic group.
    private static string NormalizeGroupId(string? id) => id.IsNullOrEmpty() ? string.Empty : id;

    /// <summary>
    /// The synthetic Favorites entry for the group dropdowns: headerless
    /// section (empty CategoryName, same as "All"), sorted right after
    /// "All" (CategorySort -1, Sort 1; "All" has Sort 0).
    /// </summary>
    public static SubItem CreateGroupItem() => new()
    {
        Id = GroupId,
        Remarks = GroupName,
        Sort = 1,
        CategoryName = string.Empty,
        CategorySort = SubCategoryLogic.AllGroupSort,
        CategoryHidden = false,
        CategoryCollapsed = false,
    };

    /// <summary>
    /// Which of <paramref name="newProfiles"/> (the set a subscription
    /// update just imported) inherit the star of
    /// <paramref name="oldFavorites"/> (the starred profiles the update
    /// is about to replace). Identity is matched in tiers, strictest
    /// first, and each new profile can be claimed by only one old
    /// favorite (duplicate configs in one sub star one replacement, not
    /// all of them):
    ///   1. full identity including remarks (the app's own
    ///      CompareProfileItem with remarks);
    ///   2. full identity ignoring remarks (provider renamed the node);
    ///   3. remarks + address + port + protocol (credentials rotated);
    ///   4. address + port + password + protocol (renamed and the
    ///      transport details changed);
    ///   5. complex configs (Custom/Outbound/policy group) have no
    ///      stable address — a Custom config's address is a local file
    ///      path that changes on re-import — so they match on
    ///      remarks + protocol only.
    /// Deliberately looser matches (remarks alone for a normal config,
    /// address alone) are NOT used: starring the wrong config is worse
    /// than losing a star whose node genuinely changed beyond tier 4.
    /// Already-starred candidates are never claimed.
    /// </summary>
    public static List<ProfileItem> MatchCarryOver(
        IReadOnlyList<ProfileItem> oldFavorites,
        IReadOnlyList<ProfileItem> newProfiles,
        Func<ProfileItem, ProfileItem, bool> sameIdentityWithRemarks,
        Func<ProfileItem, ProfileItem, bool> sameIdentityWithoutRemarks)
    {
        var claimed = new HashSet<string>();
        var matchedOld = new HashSet<ProfileItem>();
        var result = new List<ProfileItem>();
        var tiers = new Func<ProfileItem, ProfileItem, bool>[]
        {
            sameIdentityWithRemarks,
            sameIdentityWithoutRemarks,
            SameRemarksAddressPortProtocol,
            SameAddressPortPasswordProtocol,
            SameComplexRemarksProtocol,
        };
        foreach (var tier in tiers)
        {
            foreach (var old in oldFavorites)
            {
                if (matchedOld.Contains(old))
                {
                    continue;
                }
                var match = newProfiles.FirstOrDefault(candidate =>
                    !candidate.IsFavorite
                    && !claimed.Contains(candidate.IndexId)
                    && tier(old, candidate));
                if (match == null)
                {
                    continue;
                }
                claimed.Add(match.IndexId);
                matchedOld.Add(old);
                result.Add(match);
            }
        }
        return result;
    }

    private static bool SameRemarksAddressPortProtocol(ProfileItem old, ProfileItem candidate)
        => old.ConfigType == candidate.ConfigType
           && old.Port == candidate.Port
           && SameText(old.Remarks, candidate.Remarks)
           && SameText(old.Address, candidate.Address);

    private static bool SameAddressPortPasswordProtocol(ProfileItem old, ProfileItem candidate)
        => old.ConfigType == candidate.ConfigType
           && old.Port > 0
           && old.Port == candidate.Port
           && old.Password.IsNotEmpty()
           && SameText(old.Address, candidate.Address)
           && string.Equals(old.Password, candidate.Password, StringComparison.Ordinal);

    private static bool SameComplexRemarksProtocol(ProfileItem old, ProfileItem candidate)
        => old.IsComplex()
           && old.ConfigType == candidate.ConfigType
           && SameText(old.Remarks, candidate.Remarks);

    private static bool SameText(string? left, string? right)
        => left.IsNotEmpty() && right.IsNotEmpty()
           && string.Equals(left.TrimEx(), right.TrimEx(), StringComparison.OrdinalIgnoreCase);
}
