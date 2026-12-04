using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FlarePurge.Core.Auth;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Auth;

public class FavoritesEditorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static FavoriteZone F(string id, string? owner = "acc-a") => new(id, id + ".test", owner, T0);

    [Fact]
    public void Add_GoesToTheEnd_WithoutReorderingTheRest()
    {
        var result = FavoritesEditor.Set([F("z"), F("a")], "m", "m.test", true, "acc-a", T0.AddDays(1));
        result.Select(f => f.Id).Should().Equal("z", "a", "m");
        result[^1].AccountId.Should().Be("acc-a");
    }

    [Fact]
    public void Remove_KeepsTheOrderOfTheRest()
        => FavoritesEditor.Set([F("z"), F("a"), F("m")], "a", "a.test", false, "acc-a", T0)
            .Select(f => f.Id).Should().Equal("z", "m");

    [Fact]
    public void SameEditTwice_IsANoOp_AndReturnsTheSameList()
    {
        var once = FavoritesEditor.Set([F("a")], "b", "b.test", true, "acc-a", T0);
        FavoritesEditor.Set(once, "b", "b.test", true, "acc-a", T0.AddDays(3)).Should().BeSameAs(once);
        var list = new[] { F("a") };
        FavoritesEditor.Set(list, "x", "x.test", false, "acc-a", T0).Should().BeSameAs(list);
    }

    [Fact]
    public void ReAdding_KeepsTheOriginalAddedAt_WhenAlreadyPresent()
        => FavoritesEditor.Set([F("a")], "a", "a.test", true, "acc-b", T0.AddDays(9))
            .Single().Should().Be(F("a"));

    [Fact]
    public void DuplicateIds_AreToleratedAndCollapsed()
    {
        // FavoritesMerge used ToDictionary, which threw on a hand-edited or
        // corrupted file with a repeated id.
        FavoritesEditor.Set([F("a"), F("a"), F("b")], "c", "c.test", true, "acc-a", T0)
            .Select(f => f.Id).Should().Equal("a", "b", "c");
        FavoritesMerge.Merge([F("a"), F("a")], [new VisibleZone("a", "a.test", true)], "acc-a", T0)
            .Select(f => f.Id).Should().Equal("a");
    }

    [Fact]
    public void PruneMissing_DropsOnlyThatAccountsVanishedZones()
    {
        var result = FavoritesEditor.PruneMissing(
            [F("gone"), F("live"), F("other", "acc-b"), F("legacy", null)], "acc-a", ["live"]);
        result.Select(f => f.Id).Should().Equal("live", "other", "legacy");
    }

    [Fact]
    public void Merge_KeepsTheStoredOrder()
    {
        // Toggling used to move every visible favourite after the other
        // accounts' ones, so Ctrl+1..9 and the tray order changed on each click.
        var result = FavoritesMerge.Merge(
            [F("v1"), F("other", "acc-b"), F("v2")],
            [new VisibleZone("v1", "v1.test", true), new VisibleZone("v2", "v2.test", true), new VisibleZone("v3", "v3.test", true)],
            "acc-a", T0);
        result.Select(f => f.Id).Should().Equal("v1", "other", "v2", "v3");
    }

    [Fact]
    public async Task JsonStore_UpdateFavorites_DoesNotLoseConcurrentEdits()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fp-fav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new JsonAccountStore(Path.Combine(dir, "accounts.v1.json"));
            await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
                store.UpdateFavorites(f => FavoritesEditor.Set(f, "z" + i, "z" + i, true, "acc-a", T0)))));
            store.GetFavorites().Should().HaveCount(40);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
