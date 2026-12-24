namespace ServiceLib.Tests.Services.Favorites;

// SaeidN S28: Favorites group identity + subscription-update carry-over
// matching tiers (pure logic; the DB half is FavoritesDbTests).
public class FavoritesLogicTests
{
    private static ProfileItem Profile(
        string remarks, string address = "example.com", int port = 443,
        string password = "uuid-1", EConfigType type = EConfigType.VLESS,
        string network = "tcp", bool favorite = false) => new()
    {
        IndexId = Guid.NewGuid().ToString("N"),
        Remarks = remarks,
        Address = address,
        Port = port,
        Password = password,
        ConfigType = type,
        Network = network,
        IsFavorite = favorite,
    };

    // Stand-ins for ConfigDbHandler.CompareProfileItem: full identity is
    // address+port+password+network, with or without remarks.
    private static bool SameWithRemarks(ProfileItem a, ProfileItem b)
        => SameWithoutRemarks(a, b) && a.Remarks == b.Remarks;

    private static bool SameWithoutRemarks(ProfileItem a, ProfileItem b)
        => a.ConfigType == b.ConfigType && a.Address == b.Address && a.Port == b.Port
           && a.Password == b.Password && a.Network == b.Network;

    private static List<ProfileItem> Carry(
        List<ProfileItem> old, List<ProfileItem> candidates)
        => FavoritesLogic.MatchCarryOver(old, candidates, SameWithRemarks, SameWithoutRemarks);

    [Test]
    public async Task GroupItem_IsSyntheticHeaderlessAndAfterAll()
    {
        var item = FavoritesLogic.CreateGroupItem();
        await item.Id.Should().BeEqualTo(FavoritesLogic.GroupId);
        await item.Remarks.Should().BeEqualTo("★ Favorites");
        await item.CategoryName.Should().BeEqualTo(string.Empty);
        await item.CategorySort.Should().BeEqualTo(SubCategoryLogic.AllGroupSort);
        await (item.Sort > 0).Should().BeTrue(); // "All" has Sort 0
        await FavoritesLogic.IsFavoritesGroup(item.Id).Should().BeTrue();
        await FavoritesLogic.IsFavoritesGroup(string.Empty).Should().BeFalse();
        await FavoritesLogic.IsFavoritesGroup(null).Should().BeFalse();
    }

    [Test]
    public async Task CarryOver_ExactAndRenamedNodesKeepTheStar()
    {
        var old = new List<ProfileItem>
        {
            Profile("node-a", favorite: true),
            Profile("node-b", address: "b.example.com", favorite: true),
        };
        var exact = Profile("node-a");
        var renamed = Profile("node-b-renamed", address: "b.example.com");
        var other = Profile("node-c", address: "c.example.com");

        var carry = Carry(old, [other, renamed, exact]);

        await carry.Count.Should().BeEqualTo(2);
        await carry.Contains(exact).Should().BeTrue();
        await carry.Contains(renamed).Should().BeTrue();
        await carry.Contains(other).Should().BeFalse();
    }

    [Test]
    public async Task CarryOver_CredentialsRotatedMatchesRemarksAddressPortProtocol()
    {
        var old = new List<ProfileItem> { Profile("node-a", password: "uuid-old", favorite: true) };
        var rotated = Profile("node-a", password: "uuid-new");

        var carry = Carry(old, [rotated]);

        await carry.Count.Should().BeEqualTo(1);
        await carry[0].Should().BeEqualTo(rotated);
    }

    [Test]
    public async Task CarryOver_RenamedAndTransportChangedMatchesAddressPortPassword()
    {
        var old = new List<ProfileItem> { Profile("node-a", network: "tcp", favorite: true) };
        var changed = Profile("totally-new-name", network: "ws");

        var carry = Carry(old, [changed]);

        await carry.Count.Should().BeEqualTo(1);
        await carry[0].Should().BeEqualTo(changed);
    }

    [Test]
    public async Task CarryOver_CustomConfigMatchesOnRemarksAndProtocol()
    {
        // A Custom config's address is a local file path that changes on
        // re-import; remarks + protocol is its stable identity.
        var old = new List<ProfileItem>
        {
            Profile("my-custom", address: "old-file.json", port: 0,
                type: EConfigType.Custom, favorite: true),
        };
        var reimported = Profile("my-custom", address: "new-file.json", port: 0,
            type: EConfigType.Custom);
        var different = Profile("other-custom", address: "x.json", port: 0,
            type: EConfigType.Custom);

        var carry = Carry(old, [different, reimported]);

        await carry.Count.Should().BeEqualTo(1);
        await carry[0].Should().BeEqualTo(reimported);
    }

    [Test]
    public async Task CarryOver_NeverStarsOnRemarksOrAddressAlone()
    {
        var old = new List<ProfileItem> { Profile("node-a", favorite: true) };
        // Same remarks, different server entirely.
        var sameName = Profile("node-a", address: "other.example.com", port: 8443, password: "uuid-2");
        // Same address, different port/password/name.
        var sameAddress = Profile("node-z", port: 8443, password: "uuid-2");

        var carry = Carry(old, [sameName, sameAddress]);

        await carry.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task CarryOver_DuplicatesClaimOneReplacementAndStarredAreSkipped()
    {
        var old = new List<ProfileItem>
        {
            Profile("node-a", favorite: true),
            Profile("node-a", favorite: true),
        };
        var alreadyStarred = Profile("node-a", favorite: true);
        var first = Profile("node-a");
        var second = Profile("node-a");

        var carry = Carry(old, [alreadyStarred, first, second]);

        // Two old favorites, two unstarred replacements: both claimed,
        // the already-starred one never is.
        await carry.Count.Should().BeEqualTo(2);
        await carry.Contains(alreadyStarred).Should().BeFalse();
    }

    // SaeidN S29: star button beside the filter box. Existing group ids
    // as in the dropdown: "All" (null), Favorites, then subscriptions.
    private static readonly string?[] GroupIds = [null, FavoritesLogic.GroupId, "sub-a", "sub-b"];

    [Test]
    public async Task Toggle_FromAnyGroupGoesToFavorites()
    {
        await FavoritesLogic.ResolveToggleTargetId("sub-a", null, false, GroupIds)
            .Should().BeEqualTo(FavoritesLogic.GroupId);
        await FavoritesLogic.ResolveToggleTargetId(null, null, false, GroupIds)
            .Should().BeEqualTo(FavoritesLogic.GroupId);
        await FavoritesLogic.ResolveToggleTargetId(string.Empty, "sub-b", true, GroupIds)
            .Should().BeEqualTo(FavoritesLogic.GroupId);
    }

    [Test]
    public async Task Toggle_FromFavoritesReturnsToPreviousGroup()
    {
        await FavoritesLogic.ResolveToggleTargetId(FavoritesLogic.GroupId, "sub-a", true, GroupIds)
            .Should().BeEqualTo("sub-a");
        // Previous group was "All" (null id, and the empty-id spelling).
        await FavoritesLogic.ResolveToggleTargetId(FavoritesLogic.GroupId, null, true, GroupIds)
            .Should().BeNull();
        await FavoritesLogic.ResolveToggleTargetId(FavoritesLogic.GroupId, string.Empty, true, GroupIds)
            .Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task Toggle_FromFavoritesFallsBackToAll()
    {
        // No remembered group (app started in Favorites).
        await FavoritesLogic.ResolveToggleTargetId(FavoritesLogic.GroupId, null, false, GroupIds)
            .Should().BeNull();
        // Remembered subscription deleted while in Favorites.
        await FavoritesLogic.ResolveToggleTargetId(FavoritesLogic.GroupId, "gone", true, GroupIds)
            .Should().BeNull();
    }
}
