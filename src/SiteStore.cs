using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProTransfer;

sealed class SiteGroup
{
    public string Name { get; set; } = "New Group";
    public List<SiteGroup> Groups { get; set; } = [];
    public List<Site> Sites { get; set; } = [];

    public int CountSites() => Sites.Count + Groups.Sum(g => g.CountSites());
}

/// <summary>Windows encrypts each password so only this Windows user on this PC can read it.</summary>
static class Secret
{
    public static string Encrypt(string text) => text.Length == 0 ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    /// <summary>Null when it cannot be read, for example after the file was copied from another PC.</summary>
    public static string? Decrypt(string encrypted)
    {
        if (encrypted.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }
}

/// <summary>Loads and saves the site list. It lives in this user's local data folder, never with the program's code.</summary>
sealed class SiteStore
{
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly string file;
    string Backup => file + ".bak";

    const int HistoryLength = 10;

    /// <summary>Servers used before, newest first. Quick Connect ones are kept here with their encrypted password.</summary>
    public List<Site> History { get; private set; } = [];

    public SiteGroup Root { get; private set; } = new() { Name = "Sites" };

    public SiteStore(string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer");
        file = Path.Combine(folder, "sites.json");
    }

    /// <summary>Returns a plain message if something was wrong, otherwise null.</summary>
    public string? Load()
    {
        try { History = JsonSerializer.Deserialize<List<Site>>(File.ReadAllText(HistoryFile), Format) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        if (!File.Exists(file) && !File.Exists(Backup)) return null;
        if (Read(file) is SiteGroup good) { Root = good; return null; }

        // Keep the damaged file, so nothing is lost for good.
        if (File.Exists(file)) File.Move(file, file + ".damaged", overwrite: true);
        if (Read(Backup) is not SiteGroup older) return "The site list could not be read. The damaged file was kept.";
        Root = older;
        return "The site list was damaged, so the copy from the save before was used.";
    }

    string HistoryFile => Path.Combine(Path.GetDirectoryName(file)!, "history.json");

    static List<Site>? ListHolding(SiteGroup group, Guid id) =>
        group.Sites.Any(s => s.Id == id) ? group.Sites : group.Groups.Select(g => ListHolding(g, id)).FirstOrDefault(found => found != null);

    /// <summary>The saved site, as it is now, or null for one that was never saved or has been deleted.</summary>
    public Site? Find(Guid id) => ListHolding(Root, id)?.First(s => s.Id == id);

    /// <summary>Keeps what was learned while connecting and puts the server at the top of the history.</summary>
    public void Connected(Site used)
    {
        if (ListHolding(Root, used.Id) is List<Site> list)
        {
            var at = list.FindIndex(s => s.Id == used.Id);
            var known = list[at] with { TrustedCertificate = used.TrustedCertificate, NeedsSessionReuse = used.NeedsSessionReuse };
            if (known != list[at]) { list[at] = known; Save(); }
            used = known with { EncryptedPassword = "" }; // the site list already holds it
        }
        History.RemoveAll(s => s.Id == used.Id || (Find(s.Id) == null && s.Address == used.Address && s.Port == used.Port && s.UserName == used.UserName && s.Connection == used.Connection));
        History.Insert(0, used);
        if (History.Count > HistoryLength) History.RemoveRange(HistoryLength, History.Count - HistoryLength);
        SaveHistory();
    }

    /// <summary>Adds a server from the history to the top of the site list.</summary>
    public void AddSite(Site site)
    {
        Root.Sites.Add(site);
        Save();
    }

    /// <summary>Takes a server out of the history.</summary>
    public void Forget(Guid id)
    {
        History.RemoveAll(s => s.Id == id);
        SaveHistory();
    }

    void SaveHistory()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(HistoryFile + ".new", JsonSerializer.Serialize(History, Format));
        File.Move(HistoryFile + ".new", HistoryFile, overwrite: true);
    }

    static SiteGroup? Read(string path)
    {
        try { return JsonSerializer.Deserialize<SiteGroup>(File.ReadAllText(path), Format); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // ---- backups ----

    /// <summary>A copy of a group with each password changed by the given function.</summary>
    static SiteGroup Map(SiteGroup group, Func<string, string> password) => new()
    {
        Name = group.Name,
        Sites = [.. group.Sites.Select(s => s with { EncryptedPassword = password(s.EncryptedPassword) })],
        Groups = [.. group.Groups.Select(g => Map(g, password))],
    };

    /// <summary>
    /// The site list and history with passwords readable, for a backup file that is itself locked with a backup password.
    /// A password Windows cannot unlock (copied from another PC) is left out.
    /// </summary>
    public (SiteGroup Root, List<Site> History) ForBackup() =>
        (Map(Root, e => Secret.Decrypt(e) ?? ""), [.. History.Select(s => s with { EncryptedPassword = Secret.Decrypt(s.EncryptedPassword) ?? "" })]);

    /// <summary>Puts back sites and history from a backup, locking each password again for this Windows user.</summary>
    public void Restore(SiteGroup root, List<Site> history)
    {
        Root = Map(root, Secret.Encrypt);
        History = [.. history.Select(s => s with { EncryptedPassword = Secret.Encrypt(s.EncryptedPassword) })];
        Save();
        SaveHistory();
    }

    /// <summary>Writes a new file first and then swaps it in, so a crash cannot leave half a list.</summary>
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var fresh = file + ".new";
        using (var stream = new FileStream(fresh, FileMode.Create))
        {
            JsonSerializer.Serialize(stream, Root, Format);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(file)) File.Move(file, Backup, overwrite: true);
        File.Move(fresh, file, overwrite: true);
    }
}
