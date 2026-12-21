using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProTransfer;

/// <summary>One queued file or folder as kept on disk. The site is named by its id, so no address or password is in the file.</summary>
sealed record SavedItem(bool Upload, string LocalPath, string RemotePath, Guid SiteId, string BaseFolder, bool IsFolder, long Size, bool Started, bool Failed, string Problem);

/// <summary>Queues kept on disk: the one saved by itself after every change, and ones saved by hand.</summary>
static class QueueFile
{
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Where queues saved by hand go unless another place is chosen.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer", "Queues");
    /// <summary>Where each run of ProTransfer keeps its queue by itself, so a power cut or a closed window loses nothing.</summary>
    public static string AutoFolder => Path.Combine(Folder, "Auto-saves");

    public static string NewAutoSave() => Path.Combine(AutoFolder, DateTime.Now.ToString("yyyy-MM-dd_HH.mm.ss.ffffff") + ".ptq");

    /// <summary>The saved queues, newest first: only the automatic ones, or those saved by hand as well.</summary>
    public static List<string> List(bool all)
    {
        var found = new List<string>();
        foreach (var folder in all ? new[] { AutoFolder, Folder } : [AutoFolder])
            try { found.AddRange(Directory.GetFiles(folder, "*.ptq")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [.. found.OrderByDescending(File.GetLastWriteTimeUtc)];
    }

    /// <summary>Writes the whole file anew and then swaps it in, so a cut half way leaves the last good copy.</summary>
    public static void Save(string path, List<SavedItem> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var fresh = path + ".new";
        File.WriteAllText(fresh, JsonSerializer.Serialize(items, Format));
        File.Move(fresh, path, overwrite: true);
    }

    public static List<SavedItem> Load(string path)
    {
        try { return JsonSerializer.Deserialize<List<SavedItem>>(File.ReadAllText(path), Format) ?? []; }
        catch (JsonException) { return []; }
    }
}

sealed partial class TransferQueue
{
    /// <summary>Everything in the queue, apart from files fetched only to be opened.</summary>
    public List<SavedItem> Export()
    {
        lock (items)
            return [.. items.Where(i => i.WhenDone == null).Select(i => new SavedItem(i.Upload, i.LocalPath, i.RemotePath, i.Site.Id, i.BaseFolder,
                i.IsFolder, i.Size, i.Started, i.State == ItemState.Failed, i.Problem))];
    }

    /// <summary>Puts saved items back in the queue. Returns how many could not be, because their site is gone.</summary>
    public int Import(List<SavedItem> saved, Func<Guid, Site?> findSite)
    {
        var back = new List<QueueItem>();
        foreach (var s in saved)
        {
            if (findSite(s.SiteId) is not Site site) continue;
            back.Add(new QueueItem
            {
                Upload = s.Upload, LocalPath = s.LocalPath, RemotePath = s.RemotePath, Site = site, BaseFolder = s.BaseFolder,
                IsFolder = s.IsFolder, Size = s.Size, Started = s.Started, Restored = true,
                State = s.Failed ? ItemState.Failed : ItemState.Waiting, Problem = s.Problem,
            });
        }
        Add(back);
        return saved.Count - back.Count;
    }
}
