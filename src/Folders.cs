namespace ProTransfer;

/// <summary>One row in a file panel.</summary>
sealed record Entry(string Name, string FullPath, bool IsFolder, long Size, DateTime? Modified, string Attributes = "", bool IsLink = false);

/// <summary>The contents of one folder, with the totals shown under the panel.</summary>
sealed record Listing(string Path, List<Entry> Entries, long? FreeSpace)
{
    public int Files => Entries.Count(e => !e.IsFolder);
    public int FolderCount => Entries.Count(e => e.IsFolder);
    public long TotalSize => Entries.Where(e => !e.IsFolder).Sum(e => e.Size);
}

enum SortBy { Name, Size, Date }

/// <summary>Reads folders on this PC. No window code here, so it can be tested on its own.</summary>
static class Folders
{
    /// <summary>The level above C:\, which lists the drives.</summary>
    public const string ThisPc = "This PC";

    public static Listing Read(string path)
    {
        if (path == ThisPc) return ReadDrives();

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false, // a folder we cannot open must say so, not look empty
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        var entries = new List<Entry>();
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            const FileAttributes windowsOwn = FileAttributes.Hidden | FileAttributes.System;
            if ((info.Attributes & windowsOwn) == windowsOwn) continue; // desktop.ini and similar

            var isFolder = (info.Attributes & FileAttributes.Directory) != 0;
            long size = 0;
            DateTime? modified = null;
            try
            {
                if (info is FileInfo file) size = file.Length;
                modified = info.LastWriteTime;
            }
            catch (IOException) { } // removed while we were reading
            entries.Add(new Entry(info.Name, info.FullName, isFolder, size, modified));
        }

        long? free = null;
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root) && !root.StartsWith(@"\\")) free = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return new Listing(path, entries, free);
    }

    static Listing ReadDrives()
    {
        var entries = new List<Entry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var label = "";
            try { if (drive.IsReady) label = drive.VolumeLabel; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var name = label.Length > 0 ? $"{drive.Name}  ({label})" : drive.Name;
            entries.Add(new Entry(name, drive.Name, true, 0, null));
        }
        return new Listing(ThisPc, entries, null);
    }

    /// <summary>The folder above, or null when already at the top.</summary>
    public static string? Parent(string path)
    {
        if (path == ThisPc) return null;
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? ThisPc;
    }

    /// <summary>Turns what was typed in the path box into a full path.</summary>
    public static string Resolve(string typed, string current)
    {
        typed = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"'));
        if (typed.Length == 0) return current;
        if (typed.Equals(ThisPc, StringComparison.OrdinalIgnoreCase)) return ThisPc;
        if (typed.Length == 2 && typed[1] == ':') typed += Path.DirectorySeparatorChar;
        var full = current == ThisPc ? Path.GetFullPath(typed) : Path.GetFullPath(typed, current);
        if (File.Exists(full)) full = Path.GetDirectoryName(full)!;
        var root = Path.GetPathRoot(full);
        return full == root ? full : Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>Folders always come first. Ties fall back to the name.</summary>
    public static void Sort(List<Entry> entries, SortBy by, bool descending)
    {
        var direction = descending ? -1 : 1;
        entries.Sort((a, b) =>
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            var main = by switch
            {
                SortBy.Size => a.Size.CompareTo(b.Size),
                SortBy.Date => Nullable.Compare(a.Modified, b.Modified),
                _ => 0,
            };
            if (main != 0) return main * direction;
            var name = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            if (name == 0) name = string.CompareOrdinal(a.Name, b.Name);
            return by == SortBy.Name ? name * direction : name;
        });
    }
}

static class Display
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} bytes";
        if (bytes < 1024 * 1024) return $"{Math.Min(1023, Math.Round(bytes / 1024.0)):0} KB";
        double value = bytes / (1024.0 * 1024);
        foreach (var unit in new[] { "MB", "GB" })
        {
            if (value < 1023.995) return $"{value:0.00} {unit}";
            value /= 1024;
        }
        return $"{value:0.00} TB";
    }

    public static string Date(DateTime? date) =>
        date?.ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public static string Time(TimeSpan time, bool hours = false) =>
        hours || time.TotalHours >= 1 ? $"{(int)time.TotalHours:00}:{time:mm\\:ss}" : $"{time:mm\\:ss}";

    public static string Totals(Listing listing)
    {
        var size = Size(listing.TotalSize);
        if (listing.FreeSpace is long free) size += $" / {Size(free)} Free";
        return $"{listing.Files} Files, {listing.FolderCount} Folders, {listing.Entries.Count} Total ({size})";
    }
}
