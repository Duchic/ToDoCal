using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ToDoCal;

internal sealed class CompletionHistory
{
    private readonly string? path;
    private readonly Dictionary<(string Id, DateTime? Occurrence), Entry> entries = [];

    public IEnumerable<Entry> Entries => entries.Values;

    public CompletionHistory(string settingsPath, string? token = null)
    {
        if (token is null) return;
        var accountKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var settings = Path.GetFullPath(settingsPath);
        path = Path.Combine(Path.GetDirectoryName(settings)!, $"{Path.GetFileNameWithoutExtension(settings)}.completed.{accountKey}.json");
        try
        {
            foreach (var item in JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path)) ?? [])
                entries[Key(item)] = item with { Completed = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Add(IEnumerable<Entry> completed)
    {
        var changed = false;
        foreach (var item in completed)
        {
            entries[Key(item)] = item with { Completed = true };
            changed = true;
        }
        if (changed) Save();
    }

    public static (string Id, DateTime? Occurrence) Key(Entry item) => (item.Id, item.Recurring ? item.Start : null);

    public void Remove(IEnumerable<Entry> reopened)
    {
        var changed = false;
        foreach (var item in reopened) changed |= entries.Remove(Key(item));
        if (changed) Save();
    }

    private void Save()
    {
        if (path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries.Values));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
