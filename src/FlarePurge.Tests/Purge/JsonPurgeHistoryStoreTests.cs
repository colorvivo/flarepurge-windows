using System;
using System.IO;
using System.Linq;
using FlarePurge.Core.Purge;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Purge;

/// <summary>The purge history survives a restart (parity with Apple and Android).</summary>
public class JsonPurgeHistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"flarepurge-history-{Guid.NewGuid():N}");
    private string PathName => System.IO.Path.Combine(_dir, "purge-history.v1.json");
    private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.FromHours(1));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private JsonPurgeHistoryStore NewStore() => new(PathName, () => _now);

    private PurgeHistoryEntry Entry(string zone = "example.com", PurgeKind kind = PurgeKind.Everything, int minutesAgo = 0, bool ok = true)
        => new(_now.AddMinutes(-minutesAgo), kind, zone, 1, ok, ok ? "purge-id" : null, ok ? null : "Too many requests");

    [Fact]
    public void Source_SurvivesARestart_AndOldFilesReadAsTheApp()
    {
        var store = NewStore();
        store.Record(Entry("a.com") with { Source = PurgeSource.Share });
        store.Record(Entry("b.com") with { Source = PurgeSource.JumpList });
        store.Record(Entry("c.com"));

        var again = NewStore().GetAll();
        again.Select(e => e.Source).Should().Equal(PurgeSource.Share, PurgeSource.JumpList, PurgeSource.App);
        File.ReadAllText(PathName).Should().Contain("\"source\":\"Share\"").And.NotContain("\"source\":\"App\"");

        File.WriteAllText(PathName, """
            {"version":1,"entries":[
              {"timestamp":"2026-12-03T11:00:00+01:00","kind":"Urls","zone_or_account":"old.com","count":1,"success":true},
              {"timestamp":"2026-12-03T11:01:00+01:00","kind":"Urls","zone_or_account":"odd.com","count":1,"success":true,"source":"Widget"}]}
            """);
        NewStore().GetAll().Select(e => e.Source).Should().Equal(PurgeSource.App, PurgeSource.App);
    }

    [Fact]
    public void Record_SurvivesARestart_WithEveryField()
    {
        var first = NewStore();
        first.Record(Entry("a.com", PurgeKind.Urls, minutesAgo: 5));
        first.Record(new PurgeHistoryEntry(_now, PurgeKind.Other, "b.com", 3, false, null, "error text", "Revalidate by cache tag (3) · b.com"));

        var again = NewStore().GetAll();

        again.Should().HaveCount(2);
        again[0].ZoneOrAccount.Should().Be("a.com");
        again[0].Kind.Should().Be(PurgeKind.Urls);
        again[0].Timestamp.Should().Be(_now.AddMinutes(-5));
        again[1].Should().Be(new PurgeHistoryEntry(_now, PurgeKind.Other, "b.com", 3, false, null, "error text", "Revalidate by cache tag (3) · b.com"));
    }

    [Fact]
    public void File_HoldsNoToken()
    {
        NewStore().Record(Entry());
        var json = File.ReadAllText(PathName);
        json.Should().NotContainAny("token", "Bearer", "cfut_");
        json.Should().Contain("\"version\":1");
    }

    [Fact]
    public void KeepsAtMost500Entries_Newest()
    {
        var store = NewStore();
        for (var i = 0; i < JsonPurgeHistoryStore.MaxEntries + 20; i++)
            store.Record(Entry($"z{i}.com", minutesAgo: JsonPurgeHistoryStore.MaxEntries + 20 - i));

        var all = NewStore().GetAll();
        all.Should().HaveCount(500);
        all[0].ZoneOrAccount.Should().Be("z20.com");
        all[^1].ZoneOrAccount.Should().Be("z519.com");
    }

    [Fact]
    public void DropsEntriesOlderThan90Days()
    {
        var store = NewStore();
        store.Record(Entry("old.com", minutesAgo: (int)TimeSpan.FromDays(91).TotalMinutes));
        store.Record(Entry("new.com"));

        NewStore().GetAll().Select(e => e.ZoneOrAccount).Should().Equal("new.com");
    }

    [Fact]
    public void CorruptFile_SetAside_StartsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathName, "{ not json");

        var store = NewStore();
        store.GetAll().Should().BeEmpty();
        File.Exists(PathName + ".unreadable").Should().BeTrue();

        store.Record(Entry());
        NewStore().GetAll().Should().ContainSingle();
    }

    [Fact]
    public void UnknownKind_FromANewerVersion_IsSkipped()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathName, """
            {"version":1,"entries":[
              {"timestamp":"2026-12-03T10:00:00+01:00","kind":"Teleport","zone_or_account":"x.com","count":1,"success":true},
              {"timestamp":"2026-12-03T10:01:00+01:00","kind":"Hosts","zone_or_account":"y.com","count":2,"success":true}
            ]}
            """);

        NewStore().GetAll().Should().ContainSingle().Which.ZoneOrAccount.Should().Be("y.com");
    }

    [Fact]
    public void LockedFile_IsNotOverwritten_AndIsReadLater()
    {
        var store = NewStore();
        store.Record(Entry("kept.com"));

        var reopened = NewStore();
        using (File.Open(PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            reopened.Record(Entry("while-locked.com"));
        }

        reopened.Record(Entry("after.com"));
        NewStore().GetAll().Select(e => e.ZoneOrAccount).Should().Equal("kept.com", "while-locked.com", "after.com");
    }

    [Fact]
    public void Clear_EmptiesTheFile_AndRaisesChanged()
    {
        var store = NewStore();
        store.Record(Entry());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.Clear();

        raised.Should().Be(1);
        NewStore().GetAll().Should().BeEmpty();
    }

    [Fact]
    public void MissingFile_IsEmpty()
    {
        NewStore().Count.Should().Be(0);
        File.Exists(PathName).Should().BeFalse("nothing is written until something happens");
    }
}
