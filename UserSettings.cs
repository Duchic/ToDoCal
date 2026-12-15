using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ToDoCal;

internal sealed record UserSettings(bool DarkMode = false, Dictionary<string, bool>? VisibleGroups = null,
    int WorkStartMinutes = UserSettings.DefaultWorkStart, int WorkEndMinutes = UserSettings.DefaultWorkEnd,
    bool HideWeekends = false)
{
    public const int DefaultWorkStart = 8 * 60;
    public const int DefaultWorkEnd = 17 * 60;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ToDoCal", "settings.json");

    public static bool ValidWorkHours(int start, int end) => start >= 0 && start < end && end <= 24 * 60;

    public static UserSettings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new();
            return ValidWorkHours(settings.WorkStartMinutes, settings.WorkEndMinutes) ? settings
                : settings with { WorkStartMinutes = DefaultWorkStart, WorkEndMinutes = DefaultWorkEnd };
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
