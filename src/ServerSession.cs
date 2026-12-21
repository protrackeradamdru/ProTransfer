using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentFTP;
using FluentFTP.BouncyCastle;
using FluentFTP.Exceptions;

namespace ProTransfer;

enum LogKind { Reply, Command, Finished, Problem }

/// <summary>What the person is asked when Windows does not recognise a server's certificate.</summary>
/// <param name="HostKey">For SFTP: about the server's identity key, which has no name or end date.</param>
sealed record CertificateQuestion(string Address, string Owner, DateTime Expires, string Fingerprint, bool Changed, bool HostKey = false);
enum CertificateAnswer { Refuse, TrustOnce, TrustAlways }

/// <summary>A failure with a message that can be shown as it is.</summary>
sealed class ServerException(string message, bool lost) : Exception(message)
{
    /// <summary>True when the connection is gone as well.</summary>
    public bool Lost { get; } = lost;
    /// <summary>Trying again would not help, as when the password was not accepted.</summary>
    public bool Hopeless { get; init; }
    /// <summary>The server itself said no, as when it allows no more logins. Otherwise it could not be reached at all.</summary>
    public bool Answered { get; init; }
    /// <summary>The server gave a lasting no, such as "no such file" or "not allowed", so trying the same file again would not help.</summary>
    public bool Lasting { get; init; }

    public static string Seconds(int count) => count == 1 ? "1 second" : $"{count} seconds";
}

/// <summary>One login to one server. No window code here, so it can be tested on its own.</summary>
sealed partial class ServerSession : IDisposable
{
    static readonly TimeSpan IdleBeforeKeepAlive = TimeSpan.FromSeconds(45);

    const int FirstTry = 6000, Patience = 20000; // milliseconds

    readonly string password;
    AsyncFtpClient client;
    readonly Action<string, LogKind> log;
    readonly Func<CertificateQuestion, CertificateAnswer> ask;
    readonly SemaphoreSlim gate = new(1, 1); // one command at a time on one connection
    readonly CancellationTokenSource closing = new();
    string accepted = "";
    int? minutesAhead; // server clock compared with UTC, once known
    DateTime lastUsed = DateTime.UtcNow;
    bool closed, refusedCertificate, wasSecure;

    /// <summary>Includes what was learned while connecting, such as a certificate to remember.</summary>
    public Site Site { get; private set; }
    /// <summary>The site as a second login needs it, trusting whatever was trusted for this one.</summary>
    public Site SiteForMore => accepted.Length > 0 ? Site with { TrustedCertificate = accepted } : Site;
    public bool IsConnected => !closed && (sftp?.IsConnected ?? client.IsConnected);
    /// <summary>The connection dropped while nothing was being asked of it.</summary>
    public event Action<string>? Lost;

    static ServerSession() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <param name="proven">True when another login to this server has already opened file connections in the same way.</param>
    public ServerSession(Site site, string password, Action<string, LogKind> log, Func<CertificateQuestion, CertificateAnswer> ask, bool proven = false)
    {
        dataProven = proven;
        Site = site;
        this.log = log;
        this.ask = ask;
        this.password = password;
        reusingSession = site.NeedsSessionReuse && site.Connection != ConnectionType.Ftp;
        client = MakeClient(site, reusingSession);
    }

    /// <param name="reuseSession">
    /// Some secure servers insist that every file connection carries on the secure session of the first one, which
    /// .NET cannot promise. This uses the Bouncy Castle library instead, which can, but only with TLS 1.2.
    /// </param>
    AsyncFtpClient MakeClient(Site site, bool reuseSession)
    {
        var anonymous = site.Login == LoginType.Anonymous;
        var client = new AsyncFtpClient(site.Address, anonymous ? "anonymous" : site.UserName, anonymous ? "anonymous@" : password, site.Port);

        var config = client.Config;
        config.EncryptionMode = site.Connection switch
        {
            ConnectionType.FtpsExplicit => FtpEncryptionMode.Explicit, // never falls back to an open connection
            ConnectionType.FtpsImplicit => FtpEncryptionMode.Implicit,
            _ => FtpEncryptionMode.None,
        };
        config.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13; // anything older is not safe
        config.DataConnectionEncryption = true;
        if (reuseSession)
        {
            config.CustomStream = typeof(BouncyCastleFtpStream);
            config.CustomStreamConfig = new BouncyCastleFtpConfig { RequireSessionResumption = false };
        }
        config.DataConnectionType = site.DataMode switch
        {
            DataMode.Active => FtpDataConnectionType.AutoActive,
            DataMode.Passive => site.UseSiteIpForPassive ? FtpDataConnectionType.PASVEX : FtpDataConnectionType.PASV,
            _ => FtpDataConnectionType.AutoPassive,
        };
        config.ConnectTimeout = config.ReadTimeout = config.DataConnectionConnectTimeout = config.DataConnectionReadTimeout = Patience;
        config.SocketKeepAlive = true;
        config.SelfConnectMode = FtpSelfConnectMode.Never; // reconnecting is ours to decide
        config.TimeConversion = FtpDate.ServerTime;
        config.LogDurations = false;
        config.LogUserName = config.LogHost = true;
        config.LogPassword = false;
        // Line breaks in a name are still refused, but ordinary odd names must work.
        config.SanitizeUnicodeSpoofing = config.SanitizeUrlEncoding = config.SanitizeTraversal = false;
        if (site.Encoding == TextEncoding.Utf8) client.Encoding = Encoding.UTF8;
        if (site.Encoding == TextEncoding.Western) client.Encoding = Encoding.GetEncoding(1252);

        client.LegacyLogger = (_, text) => PassOnLog(text);
        client.ValidateCertificate += (_, e) => e.Accept = CheckCertificate(e.Certificate, e.PolicyErrors == System.Net.Security.SslPolicyErrors.None);
        return client;
    }

    /// <summary>Only the talk with the server goes in the log, not the toolkit's own notes.</summary>
    void PassOnLog(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("Command:")) log(line[8..].Trim(), LogKind.Command);
            else if (line.StartsWith("Response:")) log(line[9..].Trim(), LogKind.Reply);
        }
    }

    bool CheckCertificate(X509Certificate certificate, bool recognised)
    {
        if (recognised) return true;
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        if (fingerprint == Site.TrustedCertificate || fingerprint == accepted) return true;
        using var full = new X509Certificate2(certificate);
        var answer = ask(new CertificateQuestion(Site.Address, full.GetNameInfo(X509NameType.SimpleName, false), full.NotAfter, fingerprint, Site.TrustedCertificate.Length > 0));
        refusedCertificate = answer == CertificateAnswer.Refuse;
        if (refusedCertificate) return false;
        accepted = fingerprint;
        if (answer == CertificateAnswer.TrustAlways) Site = Site with { TrustedCertificate = fingerprint };
        return true;
    }

    async Task FtpConnect(CancellationToken stop)
    {
        log($"Connecting to {Site.Address}, port {Site.Port}", LogKind.Command);
        await Use(async token =>
        {
            await LogIn(token);
            return true;
        }, stop);
        if (Site.KeepAlive) _ = KeepAlive();
    }

    async Task LogIn(CancellationToken token)
    {
        await client.Connect(token);
        wasSecure = client.IsEncrypted;
        if (wasSecure) log($"Secure connection: {NameOf(client.SslProtocol)}", LogKind.Reply);
        // Without UTF-8 on offer, plain ASCII would turn accented letters into question marks.
        if (Site.Encoding == TextEncoding.Automatic && client.Encoding is ASCIIEncoding) client.Encoding = Encoding.GetEncoding(1252);
        foreach (var command in Site.CommandsAfterLogin.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            await client.Execute(command, token);
    }

    bool dataProven, reusingSession;

    /// <summary>
    /// Runs the first job that opens a file connection. If a secure server turns that connection down, logs in again
    /// in the way strict servers accept and tries once more.
    /// </summary>
    async Task<T> OverData<T>(Func<Task<T>> job, CancellationToken token)
    {
        // A strict server may leave the first try hanging instead of refusing it, so that one gets less time.
        var testing = !dataProven && !reusingSession && client.IsEncrypted;
        var config = client.Config;
        try
        {
            if (testing) config.ReadTimeout = config.DataConnectionReadTimeout = FirstTry;
            var result = await job();
            dataProven = true;
            return result;
        }
        catch (Exception e) when (testing && MayNeedReuse(e) && !token.IsCancellationRequested)
        {
            log("This server is strict about secure file connections. Logging in again with TLS 1.2", LogKind.Command);
            var old = client;
            _ = Task.Run(() => Quietly(old.Dispose));
            reusingSession = true;
            client = MakeClient(Site, reuseSession: true);
            await LogIn(token);
            var result = await job();
            dataProven = true;
            Site = Site with { NeedsSessionReuse = true };
            return result;
        }
        finally { config.ReadTimeout = config.DataConnectionReadTimeout = Patience; }
    }

    static bool MayNeedReuse(Exception e) => e switch
    {
        FtpCommandException refused => refused.CompletionCode is "425" or "426" or "435" or "450" or "522" or "534",
        _ => e is AuthenticationException or IOException or TimeoutException or FtpException,
    };

    static void Quietly(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or FtpException or SocketException or InvalidOperationException) { }
    }

    static string NameOf(SslProtocols protocol) => protocol switch
    {
        SslProtocols.Tls13 => "TLS 1.3",
        SslProtocols.Tls12 => "TLS 1.2",
        _ => protocol.ToString(),
    };

    /// <summary>Goes into a folder and lists it. An empty path means wherever the login starts.</summary>
    Task<Listing> FtpList(string path, CancellationToken stop) => Use(token => OverData(() => ListFolder(path, token), token), stop);

    async Task<Listing> ListFolder(string path, CancellationToken token)
    {
        if (path.Length > 0)
        {
            var moved = await client.Execute("CWD " + path.ReplaceLineEndings(""), token);
            if (!moved.Success) throw new ServerException(moved.Message, lost: false);
        }
        client.Config.ListingDataType = FtpDataType.Binary;
        var here = path.Length > 0 && path.StartsWith('/') ? ServerPath.Clean(path) : await client.GetWorkingDirectory(token);
        var items = await client.GetListing(here, FtpListOption.AllFiles | FtpListOption.NoPath, token);
        var utc = client.HasFeature(FtpCapability.MLST);
        if (!utc && minutesAhead == null) minutesAhead = Site.TimeOffset ?? await WorkOutClock(here, items, token);

        var entries = new List<Entry>(items.Length);
        foreach (var item in items)
        {
            if (item.Name is "." or ".." or "" || item.SubType is FtpObjectSubType.SelfDirectory or FtpObjectSubType.ParentDirectory) continue;
            var folder = item.Type != FtpObjectType.File; // a link is opened like a folder
            entries.Add(new Entry(item.Name, ServerPath.Join(here, item.Name), folder, folder ? 0 : Math.Max(0, item.Size),
                LocalTime(item.RawModified, utc ? 0 : minutesAhead ?? 0), Permissions(item), item.Type == FtpObjectType.Link));
        }
        return new Listing(here, entries, null);
    }

    static string Permissions(FtpListItem item)
    {
        if (!string.IsNullOrEmpty(item.RawPermissions)) return item.RawPermissions;
        if (item.Chmod <= 0) return "";
        var kind = item.Type switch { FtpObjectType.File => "-", FtpObjectType.Link => "l", _ => "d" };
        return kind + string.Concat($"{item.Chmod:000}"[^3..].Select(digit => (digit - '0') switch
        {
            7 => "rwx", 6 => "rw-", 5 => "r-x", 4 => "r--", 3 => "-wx", 2 => "-w-", 1 => "--x", _ => "---",
        }));
    }

    static DateTime? LocalTime(DateTime listed, int minutesAhead)
    {
        if (listed.Year < 1900) return null;
        // Old files are listed by day only; moving those by some hours could change the day.
        if (listed.TimeOfDay == TimeSpan.Zero && DateTime.UtcNow - listed > TimeSpan.FromDays(150)) return listed;
        return DateTime.SpecifyKind(listed.AddMinutes(-minutesAhead), DateTimeKind.Utc).ToLocalTime();
    }

    /// <summary>Compares the time of one file as listed with its exact UTC time.</summary>
    async Task<int?> WorkOutClock(string folder, FtpListItem[] items, CancellationToken token)
    {
        var sample = items.FirstOrDefault(i => i.Type == FtpObjectType.File && i.RawModified.TimeOfDay != TimeSpan.Zero && DateTime.UtcNow - i.RawModified < TimeSpan.FromDays(150));
        if (sample == null) return null; // try again in the next folder
        var reply = await client.Execute("MDTM " + ServerPath.Join(folder, sample.Name), token);
        if (!reply.Success || !DateTime.TryParseExact(reply.Message.Trim().Split('.')[0], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) return 0;
        var difference = (int)Math.Round((sample.RawModified - exact).TotalMinutes / 15) * 15;
        return Math.Abs(difference) <= 14 * 60 ? difference : 0;
    }

    async Task KeepAlive()
    {
        try
        {
            while (!closing.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), closing.Token);
                if (DateTime.UtcNow - lastUsed < IdleBeforeKeepAlive) continue;
                await Use(token => client.Execute("NOOP", token), closing.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (ServerException e) { if (!closed || e.Lost) Lost?.Invoke(e.Message); }
    }

    /// <summary>Runs one job at a time and turns failures into plain messages.</summary>
    async Task<T> Use<T>(Func<CancellationToken, Task<T>> job, CancellationToken stop)
    {
        await gate.WaitAsync(stop);
        try
        {
            if (closed) throw new ServerException("Not connected", lost: true);
            var result = await job(stop);
            lastUsed = DateTime.UtcNow;
            return result;
        }
        catch (OperationCanceledException)
        {
            Close(); // stopped halfway, so the connection can no longer be trusted
            throw;
        }
        catch (ServerException) { throw; }
        catch (IOException e) when (DiskFull(e))
        {
            Close(); // it stopped part way
            throw new NoRoomException("The disk on this PC is full");
        }
        catch (Exception e)
        {
            var refused = e is FtpCommandException and not FtpAuthenticationException && client.IsConnected || SftpRefused(e);
            if (!refused) Close();
            throw new ServerException(Explain(e), lost: !refused) { Hopeless = IsHopeless(e), Answered = Has<FtpCommandException>(e) || SftpTurnedDown(e), Lasting = IsLasting(e) };
        }
        finally { gate.Release(); }
    }

    /// <summary>Windows says "disk full" with codes 112 and 39; Linux, for the tests, with 28.</summary>
    static bool DiskFull(Exception e)
    {
        for (var inner = e; inner != null; inner = inner.InnerException)
            if (inner is IOException && ((inner.HResult & 0xFFFF) is 112 or 39 || inner.HResult == 28 || inner.Message.Contains("No space left on device"))) return true;
        return false;
    }

    static bool Has<T>(Exception e) where T : Exception
    {
        for (var inner = e; inner != null; inner = inner.InnerException) if (inner is T) return true;
        return false;
    }

    /// <summary>FTP replies starting with 5 are lasting; those starting with 4 mean "not right now".</summary>
    static bool IsLasting(Exception e)
    {
        for (var inner = e; inner != null; inner = inner.InnerException)
            if (inner is FtpCommandException { CompletionCode: ['5', ..] } or Renci.SshNet.Common.SftpPathNotFoundException or Renci.SshNet.Common.SftpPermissionDeniedException) return true;
        return false;
    }

    bool IsHopeless(Exception e)
    {
        for (var inner = e; inner != null; inner = inner.InnerException)
            if (inner is FtpAuthenticationException or FtpSecurityNotAvailableException or AuthenticationException or Renci.SshNet.Common.SshAuthenticationException) return true;
        return refusedCertificate;
    }

    string Explain(Exception e)
    {
        if (SftpExplain(e) is string said) return said;
        for (var inner = e; inner != null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case FtpAuthenticationException: return "The server did not accept the user name or password";
                case FtpSecurityNotAvailableException: return "This server does not offer a secure connection";
                case TimeoutException: return "The server did not answer in time";
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }: return $"No server was found called {Site.Address}";
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }: return $"Nothing is answering at {Site.Address}, port {Site.Port}";
                case SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable }: return $"{Site.Address} could not be reached";
                case AuthenticationException when refusedCertificate: return "The server's certificate was not accepted";
                case AuthenticationException:
                case IOException when Site.Connection is ConnectionType.FtpsExplicit or ConnectionType.FtpsImplicit && !wasSecure: // old servers often just hang up
                    return "A safe connection could not be made. ProTransfer only uses TLS 1.2 and 1.3";
                case IOException:
                case SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown }:
                case FtpException when inner.Message.Contains("SelfConnectMode"): // the toolkit found it gone, and may not reconnect by itself
                    return "The connection was lost";
            }
        }
        var message = e is FtpCommandException ? e.Message[(e.Message.IndexOf("Message: ") is >= 0 and var at ? at + 9 : 0)..] : e.Message;
        return message.ReplaceLineEndings(" ");
    }

    async Task FtpDisconnect()
    {
        closing.Cancel();
        if (closed) return;
        try
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await gate.WaitAsync(patience.Token);
            try { await client.Disconnect(patience.Token); }
            finally { gate.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or FtpException or TimeoutException or SocketException) { }
        Close();
    }

    void Close()
    {
        if (closed) return;
        closed = true;
        closing.Cancel();
        // Dispose can wait on the network, so it is kept away from the window.
        _ = Task.Run(() => Quietly(client.Dispose));
        if (sftp != null) _ = Task.Run(() => Quietly(sftp.Dispose));
    }

    public void Dispose() => Close();
}

/// <summary>Paths on a server, which always use forward slashes.</summary>
static class ServerPath
{
    public static string Join(string folder, string name) => folder.TrimEnd('/') + "/" + name;

    public static (string Folder, string Name) Split(string path)
    {
        path = Clean(path);
        var at = path.LastIndexOf('/');
        return (at <= 0 ? "/" : path[..at], path[(at + 1)..]);
    }

    public static string Clean(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part != ".") parts.Add(part);
        }
        return "/" + string.Join('/', parts);
    }

    public static string? Parent(string path)
    {
        path = Clean(path);
        return path == "/" ? null : Clean(path + "/..");
    }

    public static string Resolve(string typed, string current) => Clean(typed.StartsWith('/') ? typed : Join(current, typed));
}
