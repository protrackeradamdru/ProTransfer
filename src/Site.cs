namespace ProTransfer;

enum ConnectionType { Ftp, FtpsExplicit, FtpsImplicit, Sftp }
enum LoginType { Normal, Anonymous }
enum TextEncoding { Automatic, Utf8, Western }
/// <summary>What to do when a file is already at the other end.</summary>
enum WhenExists { Ask, Skip, Overwrite, Resume }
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
    public WhenExists WhenExists { get; init; }
    public DataMode DataMode { get; init; }
    public bool UseSiteIpForPassive { get; init; } = true;
    /// <summary>Fingerprint of a certificate, or for SFTP of the server's identity key, that the person chose to trust for this site.</summary>
    public string TrustedCertificate { get; init; } = "";
    /// <summary>Found out on connecting: file connections must carry on the first secure session.</summary>
    public bool NeedsSessionReuse { get; init; }

    public static int UsualPort(ConnectionType type) => type switch
    {
        ConnectionType.FtpsImplicit => 990,
        ConnectionType.Sftp => 22,
        _ => 21,
    };

    /// <summary>True for 21, 990 and 22: a port that belongs to a connection type rather than one the user picked.</summary>
    public static bool IsUsualPort(decimal port) => port is 21 or 990 or 22;
}
