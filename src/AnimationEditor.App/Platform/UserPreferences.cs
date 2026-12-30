using System.Text.Json;

namespace AnimationEditor.App.Platform;

/// <summary>
/// Persists user-level studio preferences (Recent Files history) under %LocalAppData%\AnimationEditor\settings.json.
/// </summary>
public sealed class UserPreferences
{
    private const int MaxRecentFiles = 12;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public List<string> RecentFiles { get; set; } = new();

    private static string GetSettingsPath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(appData, "AnimationEditor", "settings.json");
    }

    public static UserPreferences Load()
    {
        try
        {
            string path = GetSettingsPath();
            if (!File.Exists(path)) return new UserPreferences();
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<UserPreferences>(json, JsonOpts) ?? new UserPreferences();
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public void AddRecentFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string full = Path.GetFullPath(filePath);
        RecentFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, full);
        if (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        Save();
    }

    public void ClearRecentFiles()
    {
        RecentFiles.Clear();
        Save();
    }

    public void Save()
    {
        try
        {
            string path = GetSettingsPath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch
        {
            // Non-fatal if settings directory is read-only
        }
    }
}
