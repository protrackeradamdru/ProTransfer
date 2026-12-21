using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProTransfer;

enum StartFolder { Desktop, LastUsed, Chosen }

enum Look { Windows, Light, Dark }

/// <summary>The program's own settings, as chosen in the Settings window. Each site keeps its own server settings.</summary>
sealed record AppSettings
{
    /// <summary>How many more times a file that failed is tried before it is left as failed. 0 means never.</summary>
    public int RetryUploads { get; init; } = 3;
    public int RetryDownloads { get; init; } = 3;

    /// <summary>A transfer with no data for this many seconds is started again. 0 means never.</summary>
    public int StallSeconds { get; init; } = 60;

    /// <summary>Which questions are asked first. Turned off, the thing is simply done.</summary>
    public bool AskDelete { get; init; } = true;
    public bool AskClearQueue { get; init; } = true;
    public bool AskCloseWhileTransferring { get; init; } = true;
    public bool AskDeleteSite { get; init; } = true;
    public bool AskSaveSiteChanges { get; init; } = true;

    /// <summary>Where the PC side opens: the Desktop, the folder it was last in, or one picked here.</summary>
    public StartFolder StartIn { get; init; } = StartFolder.Desktop;
    public string ChosenFolder { get; init; } = "";
    public string LastFolder { get; init; } = "";

    /// <summary>Checks there is room on the PC before each download.</summary>
    public bool CheckFreeSpace { get; init; } = true;

    /// <summary>Light, dark, or the same as Windows.</summary>
    public Look Look { get; init; } = Look.Windows;

    /// <summary>Keeps a copy of the log on disk, one file a day for 7 days.</summary>
    public bool SaveLog { get; init; } = true;

    /// <summary>File and folder names that are never sent or fetched. Capital letters count.</summary>
    public string[] SkipList { get; init; } = [];

    /// <summary>Speed limit as a share of the measured top speed, 10 to 100. 100 means no limit.</summary>
    public int SpeedPercent { get; init; } = 100;
}

/// <summary>The skip list: names with * for any letters and ? for one letter. Capital letters count, so Sample and sample differ.</summary>
static class SkipList
{
    static string[]? made;
    static List<System.Text.RegularExpressions.Regex> masks = [];

    public static bool Skips(string name)
    {
        var now = SettingsStore.Now.SkipList;
        if (!ReferenceEquals(now, made))
        {
            masks = [.. now.Select(m => new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(m).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))];
            made = now;
        }
        return masks.Any(m => m.IsMatch(name));
    }
}

/// <summary>Loads and saves settings.json in this user's local data folder.</summary>
sealed class SettingsStore(string? folder = null)
{
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly string file = Path.Combine(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer"), "settings.json");

    public AppSettings Current { get => Now; private set => Now = value; }

    /// <summary>The settings in use, for the windows that ask questions.</summary>
    public static AppSettings Now { get; private set; } = new();

    public void Load()
    {
        try { Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Format) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Current = new(); }
    }

    /// <summary>Writes a new file first and then swaps it in, so a crash cannot leave half a file.</summary>
    public void Save(AppSettings settings)
    {
        Current = settings;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(settings, Format));
        File.Move(file + ".new", file, overwrite: true);
    }
}
