using System;
using System.IO;
using System.Linq;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Models;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Auth;

public class AccountDetailsTests
{
    private static StoredAccount Account(string label, params string[]? names)
        => new("local-1", "cf-1", label, "slot-guid", DateTimeOffset.UnixEpoch,
            names is null ? null : names);

    private static Zone ZoneOf(string? accountName)
        => new($"z-{Guid.NewGuid():N}", "example.com", "active", null, "cf", accountName, "Free", null);

    [Fact]
    public void Subtitle_UnknownNames_IsNull()
        => AccountDetails.Subtitle(Account("Work", null)).Should().BeNull();

    [Fact]
    public void Subtitle_SameAsLabel_IsNull()
        => AccountDetails.Subtitle(Account("Color Vivo", " color vivo ")).Should().BeNull();

    [Fact]
    public void Subtitle_CustomLabel_ShowsCloudflareName()
        => AccountDetails.Subtitle(Account("Work", "Color Vivo Internet")).Should().Be("Color Vivo Internet");

    [Fact]
    public void Subtitle_SeveralAccounts_ListsThemAll()
        => AccountDetails.Subtitle(Account("Color Vivo", "Color Vivo", "Cloudnews")).Should().Be("Color Vivo, Cloudnews");

    [Fact]
    public void Subtitle_NeverShowsInternalSlot()
        => AccountDetails.Subtitle(Account("Work", "Acme")).Should().NotContain("slot-guid");

    [Fact]
    public void NamesFrom_Zones_DistinctNonEmptyInOrder()
    {
        var names = AccountDetails.NamesFrom(new[] { ZoneOf("B"), ZoneOf(null), ZoneOf("A"), ZoneOf(" b "), ZoneOf("") });
        names.Should().Equal("B", "A");
    }

    [Fact]
    public void WithNames_NoChange_ReturnsNull()
    {
        var accounts = new[] { Account("Work", "Acme") };
        AccountDetails.WithNames(accounts, "local-1", new[] { "Acme" }).Should().BeNull();
        AccountDetails.WithNames(accounts, "local-1", Array.Empty<string>()).Should().BeNull();
        AccountDetails.WithNames(accounts, "other", new[] { "New" }).Should().BeNull();
    }

    [Fact]
    public void WithNames_UpdatesOnlyThatAccount()
    {
        var other = new StoredAccount("local-2", null, "Other", "slot-2", DateTimeOffset.UnixEpoch);
        var accounts = new[] { Account("Work", null), other };

        var updated = AccountDetails.WithNames(accounts, "local-1", new[] { "Acme" });

        updated.Should().NotBeNull();
        updated![0].CloudflareAccountNames.Should().Equal("Acme");
        updated[1].Should().BeSameAs(other);
    }

    [Fact]
    public void Names_RoundTripThroughStore_AndOldFilesLoadWithoutThem()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flarepurge-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonAccountStore(path);
            store.SaveAccounts(new[] { Account("Work", "Acme", "Beta"), Account("Old", null) with { Id = "local-0" } });

            var reloaded = new JsonAccountStore(path).LoadAccounts();
            reloaded.Single(a => a.Id == "local-1").CloudflareAccountNames.Should().Equal("Acme", "Beta");
            reloaded.Single(a => a.Id == "local-0").CloudflareAccountNames.Should().BeNull();
            File.ReadAllText(path).Should().NotContain("\"cloudflare_account_names\": null")
                .And.NotContain("\"cloudflare_account_names\":null");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
