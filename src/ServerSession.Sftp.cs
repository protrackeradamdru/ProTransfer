using FluentFTP;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using Renci.SshNet.Sftp;

namespace ProTransfer;

/// <summary>
/// SFTP. Each public action below goes to the SFTP version when the site uses SFTP, and to the FTP version otherwise,
/// so everything above this class works the same for both.
/// </summary>
sealed partial class ServerSession
{
    SftpClient? sftp;
    bool IsSftp => Site.Connection == ConnectionType.Sftp;

    public Task Connect(CancellationToken stop) => IsSftp ? SftpConnect(stop) : FtpConnect(stop);
    public Task Disconnect() => IsSftp ? SftpDisconnect() : FtpDisconnect();
    public Task<Listing> List(string path, CancellationToken stop) => IsSftp ? Use(token => SftpList(path, token), stop) : FtpList(path, stop);
    public Task<long?> SizeOf(string path, CancellationToken stop) => IsSftp ? Use(token => SftpSize(path, token), stop) : FtpSizeOf(path, stop);
    public Task<DateTime?> DateOf(string path, CancellationToken stop) => IsSftp ? Use(token => SftpDate(path, token), stop) : FtpDateOf(path, stop);
    public Task<bool> SetDate(string path, DateTime utc, CancellationToken stop) => IsSftp ? Use(token => SftpSetDate(path, utc), stop) : FtpSetDate(path, utc, stop);
    public Task MakeFolder(string path, CancellationToken stop) => IsSftp ? Use(token => SftpMakeFolder(path, token), stop) : FtpMakeFolder(path, stop);
    public Task<long> Upload(string localPath, string remotePath, long start, Action<long> progress, CancellationToken stop) =>
        IsSftp ? Use(token => SftpSend(localPath, remotePath, start, long.MaxValue, start > 0 ? FileMode.Open : FileMode.Create, progress, token), stop) : FtpUpload(localPath, remotePath, start, progress, stop);
    public Task<long> Download(string remotePath, string localPath, long start, Action<long> progress, CancellationToken stop) =>
        IsSftp ? Use(token => SftpFetch(remotePath, localPath, start, long.MaxValue, start > 0 ? FileMode.Open : FileMode.Create, progress, token), stop) : FtpDownload(remotePath, localPath, start, progress, stop);
    public Task Rename(string from, string to, CancellationToken stop) => IsSftp ? Use(token => SftpRename(from, to, token), stop) : FtpRename(from, to, stop);
    public Task<List<string>> Delete(Entry entry, CancellationToken stop) => IsSftp ? SftpDelete(entry, stop) : FtpDelete(entry, stop);
    public Task NewFolder(string path, CancellationToken stop) => IsSftp ? Use(token => SftpNewFolder(path, token), stop) : FtpNewFolder(path, stop);
    public Task NewFile(string path, CancellationToken stop) => IsSftp ? Use(token => SftpNewFile(path, token), stop) : FtpNewFile(path, stop);
    public Task SetPermissions(string path, string mode, CancellationToken stop) => IsSftp ? Use(token => SftpPermissions(path, mode), stop) : FtpSetPermissions(path, mode, stop);
    public Task WriteAt(string path, long offset, byte[] data, CancellationToken stop) => IsSftp ? Use(token => SftpWriteAt(path, offset, data, token), stop) : FtpWriteAt(path, offset, data, stop);
    public Task<bool> WriteAtWhile(string path, long offset, byte[] data, Func<Task<bool>> meanwhile, CancellationToken stop) =>
        IsSftp ? SftpWriteAtWhile(path, offset, data, meanwhile, stop) : FtpWriteAtWhile(path, offset, data, meanwhile, stop);
    public Task<byte[]> ReadFrom(string path, long offset, CancellationToken stop) => IsSftp ? Use(token => SftpReadFrom(path, offset, token), stop) : FtpReadFrom(path, offset, stop);
    public Task<long> UploadPart(string localPath, string remotePath, long from, long length, Action<long> progress, CancellationToken stop) =>
        IsSftp ? Use(token => SftpSend(localPath, remotePath, from, length, FileMode.OpenOrCreate, progress, token), stop) : FtpUploadPart(localPath, remotePath, from, length, progress, stop);
    public Task<long> DownloadPart(string remotePath, string localPath, long from, long length, bool toEnd, Action<long> progress, CancellationToken stop) =>
        IsSftp ? Use(token => SftpFetch(remotePath, localPath, from, toEnd ? long.MaxValue : length, FileMode.Open, progress, token), stop) : FtpDownloadPart(remotePath, localPath, from, length, toEnd, progress, stop);
    public Task Replace(string from, string to, CancellationToken stop) => IsSftp ? Use(token => SftpReplace(from, to, token), stop) : FtpReplace(from, to, stop);
    public Task DeleteQuietly(string path, CancellationToken stop) => IsSftp ? SftpDeleteQuietly(path, stop) : FtpDeleteQuietly(path, stop);
    /// <summary>SFTP servers have no common way to say what is in a file, so only FTP servers are asked.</summary>
    public Task<FtpHash?> Hash(string path, CancellationToken stop) => IsSftp ? Task.FromResult<FtpHash?>(null) : FtpHash(path, stop);

    void Say(string text) => log(text, LogKind.Command);

    // ---- logging in ----

    async Task SftpConnect(CancellationToken stop)
    {
        log($"Connecting to {Site.Address}, port {Site.Port}", LogKind.Command);
        await Use(async token =>
        {
            var methods = new List<AuthenticationMethod> { new PasswordAuthenticationMethod(Site.UserName, password) };
            // Some servers only ask for the password this way.
            var typed = new KeyboardInteractiveAuthenticationMethod(Site.UserName);
            typed.AuthenticationPrompt += (_, e) => { foreach (var prompt in e.Prompts) prompt.Response = password; };
            methods.Add(typed);
            var info = new ConnectionInfo(Site.Address, Site.Port, Site.UserName, [.. methods]) { Timeout = TimeSpan.FromMilliseconds(Patience) };
            var fresh = new SftpClient(info) { OperationTimeout = TimeSpan.FromMilliseconds(Patience) };
            fresh.HostKeyReceived += (_, e) => e.CanTrust = CheckHostKey(e);
            fresh.ErrorOccurred += (_, e) => { if (!closed) Lost?.Invoke(Explain(e.Exception)); };
            sftp = fresh;
            await fresh.ConnectAsync(token);
            if (Site.KeepAlive) fresh.KeepAliveInterval = IdleBeforeKeepAlive; // the SSH way of keeping a quiet login open
            log($"Logged in. Secure connection: SSH, {info.CurrentServerEncryption}", LogKind.Reply);
            return true;
        }, stop);
    }

    bool CheckHostKey(HostKeyEventArgs e)
    {
        var fingerprint = "SHA256:" + e.FingerPrintSHA256;
        if (fingerprint == Site.TrustedCertificate || fingerprint == accepted) return true;
        var answer = ask(new CertificateQuestion(Site.Address, e.HostKeyName, DateTime.MinValue, fingerprint, Site.TrustedCertificate.Length > 0, HostKey: true));
        refusedCertificate = answer == CertificateAnswer.Refuse;
        if (refusedCertificate) return false;
        accepted = fingerprint;
        if (answer == CertificateAnswer.TrustAlways) Site = Site with { TrustedCertificate = fingerprint };
        return true;
    }

    async Task SftpDisconnect()
    {
        closing.Cancel();
        if (closed) return;
        try
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await gate.WaitAsync(patience.Token);
            try { await Task.Run(() => sftp?.Disconnect(), patience.Token); }
            finally { gate.Release(); }
        }
        catch (Exception e) when (e is OperationCanceledException or SshException or IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
        Close();
    }

    SftpClient Sftp => sftp ?? throw new ServerException("Not connected", lost: true);

    /// <summary>A refusal from a server that is still there, as for a missing file. The login goes on.</summary>
    bool SftpRefused(Exception e) => sftp is { IsConnected: true } && e is SftpPathNotFoundException or SftpPermissionDeniedException or SftpException
        || sftp is { IsConnected: true } && e is SshException and not (SshConnectionException or SshOperationTimeoutException or SshAuthenticationException or ProxyException);

    static bool SftpTurnedDown(Exception e) => e is SshConnectionException { DisconnectReason: DisconnectReason.TooManyConnections or DisconnectReason.ServiceNotAvailable };

    string? SftpExplain(Exception e) => !IsSftp ? null : e switch
    {
        SshAuthenticationException => "The server did not accept the user name or password",
        SftpPathNotFoundException => "It is not there",
        SftpPermissionDeniedException => "The server does not allow that",
        SshOperationTimeoutException => "The server did not answer in time",
        SshConnectionException when refusedCertificate => "The server's identity key was not accepted",
        SshConnectionException { DisconnectReason: DisconnectReason.TooManyConnections } => "The server does not allow more logins",
        SshConnectionException => "The connection was lost",
        SftpException or SshException => e.Message.ReplaceLineEndings(" "),
        _ => null, // network trouble is explained as for FTP
    };

    // ---- looking ----

    string Full(string path) => path.Length == 0 ? Sftp.WorkingDirectory : path.StartsWith('/') ? ServerPath.Clean(path) : ServerPath.Resolve(path, Sftp.WorkingDirectory);

    async Task<Listing> SftpList(string path, CancellationToken token)
    {
        var here = Full(path);
        Say($"List {here}");
        var entries = new List<Entry>();
        await foreach (var item in Sftp.ListDirectoryAsync(here, token))
        {
            if (item.Name is "." or "..") continue;
            var (folder, size) = (item.IsDirectory, item.Length);
            if (item.IsSymbolicLink)
            {
                // A link is shown as what it points to. One that leads nowhere is shown as a file.
                try
                {
                    var target = await Sftp.GetAttributesAsync(item.FullName, token);
                    (folder, size) = (target.IsDirectory, target.Size);
                }
                catch (SftpPathNotFoundException) { }
                catch (SftpPermissionDeniedException) { }
            }
            entries.Add(new Entry(item.Name, ServerPath.Join(here, item.Name), folder, folder ? 0 : Math.Max(0, size),
                item.LastWriteTimeUtc.Year < 1971 ? null : item.LastWriteTimeUtc.ToLocalTime(), Permissions(item), item.IsSymbolicLink));
        }
        return new Listing(here, entries, null);
    }

    static string Permissions(ISftpFile item)
    {
        var kind = item.IsSymbolicLink ? 'l' : item.IsDirectory ? 'd' : '-';
        bool[] bits = [item.OwnerCanRead, item.OwnerCanWrite, item.OwnerCanExecute, item.GroupCanRead, item.GroupCanWrite, item.GroupCanExecute, item.OthersCanRead, item.OthersCanWrite, item.OthersCanExecute];
        return kind + string.Concat(bits.Select((on, i) => on ? "rwx"[i % 3] : '-'));
    }

    async Task<SftpFileAttributes?> Attributes(string path, CancellationToken token)
    {
        try { return await Sftp.GetAttributesAsync(Full(path), token); }
        catch (SftpPathNotFoundException) { return null; }
    }

    async Task<long?> SftpSize(string path, CancellationToken token) => await Attributes(path, token) is { IsDirectory: false } found ? found.Size : null;

    async Task<DateTime?> SftpDate(string path, CancellationToken token) => await Attributes(path, token) is { } found && found.LastWriteTimeUtc.Year > 1970 ? found.LastWriteTimeUtc : null;

    Task<bool> SftpSetDate(string path, DateTime utc) => Task.Run(() =>
    {
        try
        {
            Sftp.SetLastWriteTimeUtc(Full(path), utc);
            return true;
        }
        catch (SftpException) { return false; } // some servers do not allow it
    });

    // ---- changing things ----

    async Task<bool> SftpMakeFolder(string path, CancellationToken token)
    {
        var missing = new Stack<string>();
        for (string? at = Full(path); at != null; at = ServerPath.Parent(at))
        {
            if (await Attributes(at, token) is { IsDirectory: true }) break;
            missing.Push(at);
        }
        foreach (var folder in missing)
        {
            Say($"Make folder {folder}");
            try { await Sftp.CreateDirectoryAsync(folder, token); }
            catch (SftpException)
            {
                if (await Attributes(folder, token) is not { IsDirectory: true }) throw;
            } // made by another connection meanwhile
        }
        return true;
    }

    async Task<bool> SftpRename(string from, string to, CancellationToken token)
    {
        if (!from.Equals(to, StringComparison.OrdinalIgnoreCase) && await Attributes(to, token) != null)
            throw new ServerException($"{ServerPath.Split(to).Name} is already there", lost: false);
        Say($"Rename {from} to {to}");
        await Exact("RequestRenameAsync", token, Full(from), Full(to));
        return true;
    }

    /// <summary>Puts a finished file in place of one that may be there already.</summary>
    async Task<bool> SftpReplace(string from, string to, CancellationToken token)
    {
        Say($"Rename {from} to {to}");
        try { await Task.Run(() => Exact("RequestPosixRename", Full(from), Full(to)), token); } // replaces, where the server can
        catch (SshException)
        {
            if (await Attributes(to, token) != null) await Exact("RequestRemoveAsync", token, Full(to));
            await Exact("RequestRenameAsync", token, Full(from), Full(to));
        }
        return true;
    }

    /// <summary>Deletes for good. A link is removed itself; whatever it points to is left alone.</summary>
    async Task<List<string>> SftpDelete(Entry entry, CancellationToken stop)
    {
        var problems = new List<string>();
        await Remove(entry, 0);
        return problems;

        async Task<bool> Remove(Entry item, int depth)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                if (item.IsFolder && !item.IsLink)
                {
                    if (depth > 100) throw new ServerException("too many folders inside each other", lost: false);
                    var emptied = true;
                    foreach (var child in (await List(item.FullPath, stop)).Entries) emptied &= await Remove(child, depth + 1);
                    if (!emptied) return false;
                    Say($"Delete folder {item.FullPath}");
                    await Use(async token => { await Sftp.DeleteDirectoryAsync(item.FullPath, token); return true; }, stop);
                }
                else
                {
                    Say($"Delete {item.FullPath}");
                    await Use(async token => { await Exact("RequestRemoveAsync", token, item.FullPath); return true; }, stop);
                }
                return true;
            }
            catch (ServerException e) when (!e.Lost)
            {
                problems.Add($"{item.FullPath}: {e.Message}");
                return false;
            }
        }
    }

    async Task SftpDeleteQuietly(string path, CancellationToken stop)
    {
        try { await Use(async token => { await Exact("RequestRemoveAsync", token, Full(path)); return true; }, stop); }
        catch (ServerException) { }
    }

    async Task<bool> SftpNewFolder(string path, CancellationToken token)
    {
        if (await Attributes(path, token) != null) throw new ServerException($"{ServerPath.Split(path).Name} is already there", lost: false);
        Say($"Make folder {path}");
        await Sftp.CreateDirectoryAsync(Full(path), token);
        return true;
    }

    async Task<bool> SftpNewFile(string path, CancellationToken token)
    {
        if (await Attributes(path, token) != null) throw new ServerException($"{ServerPath.Split(path).Name} is already there", lost: false);
        Say($"Make file {path}");
        await using var made = await Sftp.OpenAsync(Full(path), FileMode.CreateNew, FileAccess.Write, token);
        return true;
    }

    Task<bool> SftpPermissions(string path, string mode) => Task.Run(() =>
    {
        Say($"Permissions {mode} {path}");
        Sftp.ChangePermissions(Full(path), short.Parse(mode)); // written as typed, for example 755
        return true;
    });

    // ---- sending and fetching ----

    /// <summary>Sends up to <paramref name="length"/> bytes from <paramref name="from"/>, into the same place on the server.</summary>
    async Task<long> SftpSend(string localPath, string remotePath, long from, long length, FileMode mode, Action<long> progress, CancellationToken token)
    {
        Say($"{(length == long.MaxValue ? "Upload" : "Upload part")} {remotePath}{(from > 0 ? $" from byte {from}" : "")}");
        await using var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        file.Position = from;
        await using var remote = await Sftp.OpenAsync(Full(remotePath), mode, FileAccess.Write, token);
        remote.Position = from;
        var buffer = new byte[Chunk];
        long done = 0;
        while (done < length)
        {
            var count = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - done)), token);
            if (count == 0) break;
            await remote.WriteAsync(buffer.AsMemory(0, count), token);
            await Speed.Take(count, token);
            done += count;
            progress(done);
        }
        await remote.FlushAsync(token);
        return done;
    }

    /// <summary>Fetches up to <paramref name="length"/> bytes from <paramref name="from"/>, into the same place in a local file.</summary>
    async Task<long> SftpFetch(string remotePath, string localPath, long from, long length, FileMode mode, Action<long> progress, CancellationToken token)
    {
        Say($"{(length == long.MaxValue ? "Download" : "Download part")} {remotePath}{(from > 0 ? $" from byte {from}" : "")}");
        await using var remote = await Sftp.OpenAsync(Full(remotePath), FileMode.Open, FileAccess.Read, token);
        remote.Position = from;
        await using var file = new FileStream(localPath, mode, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.Asynchronous);
        file.Position = from;
        var buffer = new byte[Chunk];
        long done = 0;
        while (done < length)
        {
            var count = await remote.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - done)), token);
            if (count == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, count), token);
            await Speed.Take(count, token);
            done += count;
            progress(done);
        }
        return done;
    }

    /// <summary>Writing at the very start makes the file afresh, as for FTP; anywhere else leaves the rest alone.</summary>
    async Task<bool> SftpWriteAt(string path, long offset, byte[] data, CancellationToken token)
    {
        await using var remote = await Sftp.OpenAsync(Full(path), offset == 0 ? FileMode.Create : FileMode.OpenOrCreate, FileAccess.Write, token);
        remote.Position = offset;
        await remote.WriteAsync(data, token);
        await remote.FlushAsync(token);
        return true;
    }

    async Task<bool> SftpWriteAtWhile(string path, long offset, byte[] data, Func<Task<bool>> meanwhile, CancellationToken stop)
    {
        // An SFTP file can be written from several logins at once, but the question is asked the same way as for FTP.
        var result = await meanwhile();
        await Use(token => SftpWriteAt(path, offset, data, token), stop);
        return result;
    }

    async Task<byte[]> SftpReadFrom(string path, long offset, CancellationToken token)
    {
        await using var remote = await Sftp.OpenAsync(Full(path), FileMode.Open, FileAccess.Read, token);
        remote.Position = offset;
        using var kept = new MemoryStream();
        await remote.CopyToAsync(kept, token);
        return kept.ToArray();
    }

    // SSH.NET swaps every path for the place it really leads to before it deletes or renames.
    // For a link that is the file or folder the link points to, so deleting a link would delete the real file.
    // ProTransfer's paths are already full paths, so these go to the server exactly as they are.
    static readonly System.Reflection.FieldInfo SessionField = typeof(SftpClient).GetField("_sftpSession", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
        ?? throw new MissingFieldException("SftpClient._sftpSession");
    static readonly Type SessionType = typeof(SftpClient).Assembly.GetType("Renci.SshNet.Sftp.ISftpSession") ?? throw new TypeLoadException("ISftpSession");

    object ExactSession() => SessionField.GetValue(Sftp) ?? throw new SshConnectionException("Client not connected.");

    async Task Exact(string request, CancellationToken token, params string[] paths)
    {
        var method = SessionType.GetMethod(request) ?? throw new MissingMethodException(request);
        try { await (Task)method.Invoke(ExactSession(), [.. paths.Cast<object>(), token])!; }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException); }
    }

    void Exact(string request, string from, string to)
    {
        var method = SessionType.GetMethod(request) ?? throw new MissingMethodException(request);
        try { method.Invoke(ExactSession(), [from, to]); }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException); }
    }
}
