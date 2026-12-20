using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProTransfer;

enum ConnectionType { Ftp, FtpsExplicit, FtpsImplicit, Sftp }
enum LoginType { Normal, Anonymous }
enum TextEncoding { Automatic, Utf8, Western }
enum DataMode { Automatic, Passive, Active }

/// <summary>One saved server. The password is only ever held here in its encrypted form.</summary>
sealed record Site
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "New Site";
    public ConnectionType Connection { get; init; }
    public string Address { get; init; } = "";
    public int Port { get; init; } = 21;
    public LoginType Login { get; init; }
    public string UserName { get; init; } = "";
    public string EncryptedPassword { get; init; } = "";
    public string RemotePath { get; init; } = "";
    public string LocalPath { get; init; } = "";
    /// <summary>Server clock difference in minutes. Null means work it out.</summary>
    public int? TimeOffset { get; init; }
    public string Notes { get; init; } = "";
    public bool KeepAlive { get; init; } = true;
    public TextEncoding Encoding { get; init; }
    public int RetryDelay { get; init; } = 3;
    public int RetryCount { get; init; } = 3;
    public string CommandsAfterLogin { get; init; } = "";
    public int Threads { get; init; } = 1;
    public DataMode DataMode { get; init; }
    public bool UseSiteIpForPassive { get; init; } = true;

    public static int UsualPort(ConnectionType type) => type switch
    {
        ConnectionType.FtpsImplicit => 990,
        ConnectionType.Sftp => 22,
        _ => 21,
    };
}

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

    public SiteGroup Root { get; private set; } = new() { Name = "Sites" };

    public SiteStore(string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer");
        file = Path.Combine(folder, "sites.json");
    }

    /// <summary>Returns a plain message if something was wrong, otherwise null.</summary>
    public string? Load()
    {
        if (!File.Exists(file) && !File.Exists(Backup)) return null;
        if (Read(file) is SiteGroup good) { Root = good; return null; }

        // Keep the damaged file, so nothing is lost for good.
        if (File.Exists(file)) File.Move(file, file + ".damaged", overwrite: true);
        if (Read(Backup) is not SiteGroup older) return "The site list could not be read. The damaged file was kept.";
        Root = older;
        return "The site list was damaged, so the copy from the save before was used.";
    }

    static SiteGroup? Read(string path)
    {
        try { return JsonSerializer.Deserialize<SiteGroup>(File.ReadAllText(path), Format); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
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
