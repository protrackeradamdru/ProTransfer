namespace ProTransfer;

/// <summary>
/// Saves the log to one file a day in LocalAppData\ProTransfer\Logs, and clears out files more than 30 days old.
/// Passwords never reach the log, so they never reach these files either.
/// </summary>
sealed class LogFile : IDisposable
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer", "Logs");

    readonly object gate = new();
    StreamWriter? writer;
    DateTime day;
    bool broken;

    public LogFile()
    {
        _ = Task.Run(Tidy);
    }

    public void Write(string line)
    {
        lock (gate)
        {
            if (broken) return;
            try
            {
                if (writer == null || day != DateTime.Today)
                {
                    writer?.Dispose();
                    day = DateTime.Today;
                    Directory.CreateDirectory(Folder);
                    var stream = new FileStream(Path.Combine(Folder, $"{day:yyyy-MM-dd}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer = new StreamWriter(stream) { AutoFlush = true };
                }
                writer.WriteLine(line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                broken = true; // a full or locked disk: carry on without the file rather than fail on every line
            }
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
        lock (gate)
        {
            writer?.Dispose();
            writer = null;
            broken = true;
        }
    }
}
