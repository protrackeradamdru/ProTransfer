namespace ProTransfer;

/// <summary>
/// Saves the log to one file a day in LocalAppData\ProTransfer\Logs, and clears out files more than 30 days old.
/// Passwords never reach the log, so they never reach these files either.
/// </summary>
sealed class LogFile : IDisposable
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer", "Logs");

    readonly object gate = new();
    readonly List<string> waiting = [];
    readonly System.Threading.Timer beat;
    bool broken, stopped;

    public LogFile()
    {
        _ = Task.Run(Tidy);
        beat = new System.Threading.Timer(_ => Flush(), null, 1000, 1000);
    }

    public void Write(string line)
    {
        lock (gate) if (!stopped) waiting.Add(line);
    }

    /// <summary>Adds the waiting lines and closes the file again, so Windows always shows its real size.</summary>
    void Flush()
    {
        lock (gate)
        {
            if (waiting.Count == 0 || broken) { waiting.Clear(); return; }
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllLines(Path.Combine(Folder, $"{DateTime.Today:yyyy-MM-dd}.log"), waiting);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                broken = true; // a full or locked disk: carry on without the file rather than fail every second
            }
            waiting.Clear();
        }
    }

    static void Tidy()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).GetFiles("*.log"))
                if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30))
                    try { old.Delete(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        beat.Dispose();
        Flush();
        lock (gate) stopped = true;
    }
}
