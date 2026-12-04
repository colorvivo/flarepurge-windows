using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Auth;

// Audit W-06: one sign-out that removes token, cached zones and favourites.
public class AccountSignOutTests
{
    private sealed class MemoryAccountStore : IAccountStore
    {
        public List<StoredAccount> Accounts { get; } = new();
        public string? Active { get; set; }
        public List<FavoriteZone> Favorites { get; set; } = new();
        public IReadOnlyList<StoredAccount> LoadAccounts() => Accounts.ToArray();
        public void SaveAccounts(IReadOnlyList<StoredAccount> accounts) { Accounts.Clear(); Accounts.AddRange(accounts); }
        public string? GetActiveAccountId() => Active;
        public void SetActiveAccountId(string? id) => Active = id;
        public Preferences GetPreferences() => Preferences.Default;
        public void SavePreferences(Preferences preferences) { }
        public IReadOnlyList<FavoriteZone> GetFavorites() => Favorites.ToArray();
        public void SaveFavorites(IReadOnlyList<FavoriteZone> favorites) => Favorites = favorites.ToList();
        public void UpdateFavorites(System.Func<IReadOnlyList<FavoriteZone>, IReadOnlyList<FavoriteZone>> update) => Favorites = update(Favorites).ToList();
        public bool RenameAccount(string id, string newLabel) => false;
    }

    private sealed class MemoryZoneCache : IZoneCacheStore
    {
        private readonly ConcurrentDictionary<string, ZoneCacheEntry> _entries = new();
        public ZoneCacheEntry? Get(string id) => _entries.TryGetValue(id, out var e) ? e : null;
        public void Save(string id, IReadOnlyList<Zone> zones)
            => _entries[id] = new ZoneCacheEntry(id, DateTimeOffset.UtcNow, zones.Select(CachedZone.From).ToArray());
        public void Delete(string id) => _entries.TryRemove(id, out _);
        public void Clear() => _entries.Clear();
    }

    private static Zone Z(string id) => new(id, id + ".example", "active", null, "cf", "CF", "Free", null);
    private static StoredAccount Acc(string id) => new(id, null, "label-" + id, "slot-" + id, DateTimeOffset.UtcNow);
    private static FavoriteZone Fav(string zoneId, string? owner) => new(zoneId, zoneId + ".example", owner, DateTimeOffset.UtcNow);

    private readonly MemoryAccountStore _store = new();
    private readonly EphemeralKeychain _keychain = new();
    private readonly MemoryZoneCache _cache = new();

    public AccountSignOutTests()
    {
        foreach (var id in new[] { "a", "b" })
        {
            _store.Accounts.Add(Acc(id));
            _keychain.Save("token-" + id, "slot-" + id);
        }
        _store.Active = "a";
        _cache.Save("a", new[] { Z("za1"), Z("shared") });
        _cache.Save("b", new[] { Z("zb1"), Z("shared") });
        _store.Favorites = new()
        {
            Fav("za1", "a"),          // owned by a
            Fav("zb1", "b"),          // owned by b
            Fav("legacy-a", null),    // legacy, unknown zone → kept
            Fav("shared", null),      // legacy, zone in both caches → kept
        };
        _cache.Save("a", new[] { Z("za1"), Z("shared"), Z("legacy-a2") });
        _store.Favorites.Add(Fav("legacy-a2", null)); // legacy, only in a's cache → removed
    }

    [Fact]
    public void SignOut_RemovesTokenCacheAndFavouritesOfThatAccountOnly()
    {
        var result = AccountSignOut.SignOut(_store, _keychain, _cache, "a");

        result.AccountRemoved.Should().BeTrue();
        _store.Accounts.Select(a => a.Id).Should().Equal("b");
        _keychain.LoadToken("slot-a").Should().BeNull();
        _keychain.LoadToken("slot-b").Should().Be("token-b");
        _cache.Get("a").Should().BeNull();
        _cache.Get("b").Should().NotBeNull();
        _store.Favorites.Select(f => f.Id).Should().BeEquivalentTo("zb1", "legacy-a", "shared");
        result.FavoritesRemoved.Should().Be(2);
    }

    [Fact]
    public void SignOut_ActiveAccount_ActivatesARemainingOne()
    {
        var result = AccountSignOut.SignOut(_store, _keychain, _cache, "a");

        result.NewActiveAccountId.Should().Be("b");
        _store.Active.Should().Be("b");
        result.RemainingAccounts.Should().Be(1);
    }

    [Fact]
    public void SignOut_InactiveAccount_KeepsActiveSelection()
    {
        var result = AccountSignOut.SignOut(_store, _keychain, _cache, "b");

        result.NewActiveAccountId.Should().Be("a");
        _store.Active.Should().Be("a");
        _store.Favorites.Select(f => f.Id).Should().NotContain("zb1");
    }

    [Fact]
    public void SignOut_LastAccount_ClearsActiveAndEverything()
    {
        AccountSignOut.SignOut(_store, _keychain, _cache, "a");
        var result = AccountSignOut.SignOut(_store, _keychain, _cache, "b");

        result.RemainingAccounts.Should().Be(0);
        result.NewActiveAccountId.Should().BeNull();
        _store.Active.Should().BeNull();
        _keychain.ListAccounts().Should().BeEmpty();
        _cache.Get("b").Should().BeNull();
    }

    [Fact]
    public void SignOut_UnknownAccount_IsANoOpForOtherAccounts_AndStillCleansItsLeftovers()
    {
        _cache.Save("ghost", new[] { Z("zg") });
        _store.Favorites.Add(Fav("zg-owned", "ghost"));

        var result = AccountSignOut.SignOut(_store, _keychain, _cache, "ghost");

        result.AccountRemoved.Should().BeFalse();
        _store.Accounts.Should().HaveCount(2);
        _store.Active.Should().Be("a");
        _keychain.ListAccounts().Should().HaveCount(2);
        _cache.Get("ghost").Should().BeNull();
        _store.Favorites.Select(f => f.Id).Should().NotContain("zg-owned");
    }

    [Fact]
    public void SignOut_IsIdempotent()
    {
        AccountSignOut.SignOut(_store, _keychain, _cache, "a");
        var favs = _store.Favorites.ToArray();

        var again = AccountSignOut.SignOut(_store, _keychain, _cache, "a");

        again.AccountRemoved.Should().BeFalse();
        again.FavoritesRemoved.Should().Be(0);
        _store.Favorites.Should().Equal(favs);
        _store.Accounts.Select(a => a.Id).Should().Equal("b");
    }
}
