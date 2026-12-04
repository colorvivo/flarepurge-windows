using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlarePurge.Core.Auth;
using FlarePurge.Core.Json;

namespace FlarePurge.Core.Purge;

/// <summary>
/// Purge history kept across restarts, as JSON next to <c>accounts.v1.json</c>
/// (<c>purge-history.v1.json</c>), like the Apple and Android apps: at most
/// <see cref="MaxEntries"/> entries and none older than <see cref="MaxAge"/>.
/// Device-local, never synced. It holds what the history screen shows (time,
/// kind, zone or account name, count, result, purge id, error text) and never
/// a token, an account secret or the purged URLs.
///
/// Writes are atomic (temp file + move, as the favourites). A file that cannot
/// be parsed is set aside as <c>.unreadable</c> and the history starts empty;
/// a file that cannot be read right now (locked by an antivirus or a backup)
/// is left alone and read again on the next access, so it is never
/// overwritten with an empty history.
/// </summary>
public sealed class JsonPurgeHistoryStore : IPurgeHistoryStore
{
    public const int MaxEntries = 500;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);
    public const int FileVersion = 1;

    private readonly string _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private List<PurgeHistoryEntry>? _entries;

    public event EventHandler? Changed;

    public JsonPurgeHistoryStore(string? path = null, Func<DateTimeOffset>? now = null)
    {
        _path = path ?? DefaultPath();
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public static string DefaultPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "FlarePurge", "purge-history.v1.json");
    }

    public int Count
    {
        get { lock (_gate) return Entries(out _).Count; }
    }

    /// <summary>Oldest first, like <see cref="InMemoryPurgeHistoryStore"/>.</summary>
    public IReadOnlyList<PurgeHistoryEntry> GetAll()
    {
        lock (_gate) return Entries(out _).ToArray();
    }

    public void Record(PurgeHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            var list = Entries(out var readable);
            list.Add(entry);
            Prune(list);
            if (readable) Save(list);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        bool changed;
        lock (_gate)
        {
            var list = Entries(out _);
            changed = list.Count > 0;
            list.Clear();
            // Clearing is what the user asked for: write it even over a locked read.
            Save(list);
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    // readable = false while the file exists but could not be opened; the
    // entries recorded meanwhile stay in memory and the file is not touched.
    private List<PurgeHistoryEntry> Entries(out bool readable)
    {
        if (_entries is { } loaded) { readable = true; return loaded; }
        var (entries, ok) = Load();
        if (ok)
        {
            Prune(entries);
            _entries = entries;
        }
        else
        {
            _pending ??= new List<PurgeHistoryEntry>();
        }
        readable = ok;
        return ok ? entries : _pending!;
    }

    private List<PurgeHistoryEntry>? _pending;

    private (List<PurgeHistoryEntry> Entries, bool Ok) Load()
    {
        var pending = _pending ?? new List<PurgeHistoryEntry>();
        if (!File.Exists(_path)) { _pending = null; return (pending, true); }
        StoredPurgeHistory? data;
        try
        {
            using var stream = File.OpenRead(_path);
            data = JsonSerializer.Deserialize(stream, CoreJsonContext.Default.StoredPurgeHistory);
        }
        catch (JsonException)
        {
            SetAside();
            _pending = null;
            return (pending, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (pending, false);
        }

        var list = (data?.Entries ?? [])
            .Select(e => e.ToEntry())
            .Where(e => e is not null)
            .Select(e => e!)
            .OrderBy(e => e.Timestamp)
            .ToList();
        // Anything recorded while the file was locked goes after what was on disk.
        list.AddRange(pending);
        _pending = null;
        return (list, true);
    }

    private void Prune(List<PurgeHistoryEntry> list)
    {
        var cutoff = _now() - MaxAge;
        list.RemoveAll(e => e.Timestamp < cutoff);
        if (list.Count > MaxEntries) list.RemoveRange(0, list.Count - MaxEntries);
    }

    private void Save(List<PurgeHistoryEntry> list)
    {
        var data = new StoredPurgeHistory(FileVersion, list.Select(StoredPurgeEntry.From).ToArray());
        try
        {
            AtomicFile.Write(_path, stream =>
                JsonSerializer.Serialize(stream, data, CoreJsonContext.Default.StoredPurgeHistory));
            _entries = list;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the history stays in memory for this session.
            _entries = list;
        }
    }

    private void SetAside()
    {
        try { File.Move(_path, _path + ".unreadable", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left as is */ }
    }
}

/// <summary>On-disk shape of <c>purge-history.v1.json</c>.</summary>
public sealed record StoredPurgeHistory(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entries")] IReadOnlyList<StoredPurgeEntry>? Entries);

public sealed record StoredPurgeEntry(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("zone_or_account")] string? ZoneOrAccount,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("purge_id")] string? PurgeId,
    [property: JsonPropertyName("error")] string? ErrorMessage,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("source")] string? Source = null)
{
    public static StoredPurgeEntry From(PurgeHistoryEntry e)
        => new(e.Timestamp, e.Kind.ToString(), e.ZoneOrAccount, e.Count, e.Success, e.PurgeId, e.ErrorMessage, e.Description,
            e.Source == PurgeSource.App ? null : e.Source.ToString());

    /// <summary>Null for an entry this version cannot show (unknown kind, no name).</summary>
    public PurgeHistoryEntry? ToEntry()
    {
        if (string.IsNullOrEmpty(ZoneOrAccount)) return null;
        if (!Enum.TryParse<PurgeKind>(Kind, ignoreCase: false, out var kind) || !Enum.IsDefined(kind)) return null;
        // An unknown or missing source (older files) reads as the app itself.
        var source = Enum.TryParse<PurgeSource>(Source, ignoreCase: false, out var s) && Enum.IsDefined(s) ? s : PurgeSource.App;
        return new PurgeHistoryEntry(Timestamp, kind, ZoneOrAccount, Count, Success, PurgeId, ErrorMessage, Description, source);
    }
}
