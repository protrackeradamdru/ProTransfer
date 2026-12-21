using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProTransfer;

/// <summary>
/// One .ptbackup file holding the site list with passwords, the Quick Connect history and the settings.
/// The whole file is locked with a backup password: AES-256 (CBC) for secrecy and HMAC-SHA256 to catch any
/// change, with both keys made from the password by PBKDF2-SHA256 at 600,000 rounds. Without the password
/// nothing in it can be read.
/// </summary>
static class SettingsBackup
{
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static readonly byte[] Mark = "PTBACKUP1"u8.ToArray();
    const int Rounds = 600_000, SaltSize = 16, IvSize = 16, TagSize = 32;

    public static void Write(string path, string password, SiteGroup root, List<Site> history, AppSettings settings)
    {
        using var plain = new MemoryStream();
        using (var zip = new ZipArchive(plain, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "sites.json", root);
            Add(zip, "history.json", history);
            Add(zip, "settings.json", settings);
        }
        var data = plain.ToArray();
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var iv = RandomNumberGenerator.GetBytes(IvSize);
        var (secret, check) = Keys(password, salt);
        byte[] locked;
        using (var aes = Aes.Create()) { aes.Key = secret; locked = aes.EncryptCbc(data, iv); }
        CryptographicOperations.ZeroMemory(data);
        var tag = HMACSHA256.HashData(check, (byte[])[.. Mark, .. salt, .. iv, .. locked]);

        var fresh = path + ".new";
        using (var file = new FileStream(fresh, FileMode.Create))
        {
            file.Write(Mark);
            file.Write(salt);
            file.Write(iv);
            file.Write(tag);
            file.Write(locked);
            file.Flush(flushToDisk: true);
        }
        File.Move(fresh, path, overwrite: true);

        static void Add<T>(ZipArchive zip, string name, T value)
        {
            using var stream = zip.CreateEntry(name).Open();
            JsonSerializer.Serialize(stream, value, Format);
        }
    }

    /// <summary>Opens a backup, or throws InvalidDataException with a plain reason.</summary>
    public static (SiteGroup Root, List<Site> History, AppSettings Settings) Read(string path, string password)
    {
        var all = File.ReadAllBytes(path);
        var head = Mark.Length + SaltSize + IvSize + TagSize;
        if (all.Length < head || !all.AsSpan(0, Mark.Length).SequenceEqual(Mark)) throw new InvalidDataException("It is not a ProTransfer backup");
        var salt = all[Mark.Length..(Mark.Length + SaltSize)];
        var iv = all[(Mark.Length + SaltSize)..(Mark.Length + SaltSize + IvSize)];
        var tag = all[(Mark.Length + SaltSize + IvSize)..head];
        var locked = all[head..];
        var (secret, check) = Keys(password, salt);
        if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(check, (byte[])[.. Mark, .. salt, .. iv, .. locked])))
            throw new InvalidDataException("The backup password is wrong, or the file has been changed");
        byte[] data;
        try { using var aes = Aes.Create(); aes.Key = secret; data = aes.DecryptCbc(locked, iv); }
        catch (CryptographicException) { throw new InvalidDataException("The backup is damaged"); }
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            T Get<T>(string name) where T : class
            {
                using var stream = (zip.GetEntry(name) ?? throw new InvalidDataException($"It has no {name} in it")).Open();
                return JsonSerializer.Deserialize<T>(stream, Format) ?? throw new InvalidDataException($"Its {name} is empty");
            }
            return (Get<SiteGroup>("sites.json"), Get<List<Site>>("history.json"), Get<AppSettings>("settings.json"));
        }
        catch (JsonException) { throw new InvalidDataException("The backup is damaged"); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    /// <summary>One 64-byte result split in two: a key for AES and a separate key for the HMAC check.</summary>
    static (byte[] Secret, byte[] Check) Keys(string password, byte[] salt)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        byte[] both;
        try { both = Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Rounds, HashAlgorithmName.SHA256, 64); }
        catch (CryptographicException) { both = Pbkdf2(bytes, salt, Rounds, 64); } // where Windows' own one is missing (Wine)
        return (both[..32], both[32..]);
    }

    /// <summary>PBKDF2 with HMAC-SHA256 as written in RFC 8018, giving the same result as Windows' own.</summary>
    public static byte[] Pbkdf2(byte[] password, byte[] salt, int rounds, int length)
    {
        using var mac = new HMACSHA256(password);
        var result = new byte[length];
        for (int block = 1, done = 0; done < length; block++)
        {
            var u = mac.ComputeHash([.. salt, (byte)(block >> 24), (byte)(block >> 16), (byte)(block >> 8), (byte)block]);
            var t = (byte[])u.Clone();
            for (var i = 1; i < rounds; i++)
            {
                u = mac.ComputeHash(u);
                for (var j = 0; j < t.Length; j++) t[j] ^= u[j];
            }
            var take = Math.Min(t.Length, length - done);
            Array.Copy(t, 0, result, done, take);
            done += take;
        }
        return result;
    }
}
