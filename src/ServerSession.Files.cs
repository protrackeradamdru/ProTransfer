using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using FluentFTP;
using FluentFTP.Client.BaseClient;
using FluentFTP.Streams;

namespace ProTransfer;

/// <summary>Sending, fetching and checking single files.</summary>
sealed partial class ServerSession
{
    const int Chunk = 128 * 1024;

    AsyncFtpClient? binary; // the login that has been switched to binary

    /// <summary>The size of a file on the server, or null when there is no such file.</summary>
    Task<long?> FtpSizeOf(string path, CancellationToken stop) => Use(token => ReadSize(path, token), stop);

    async Task<long?> ReadSize(string path, CancellationToken token)
    {
        if (client.HasFeature(FtpCapability.SIZE))
        {
            await UseBinary(token); // some servers refuse SIZE in text mode
            var reply = await client.Execute("SIZE " + OneLine(path), token);
            if (reply.Success && long.TryParse(reply.Message.Trim(), out var size)) return size;
            if (reply.Code.StartsWith("55")) return null;
        }
        var (folder, name) = ServerPath.Split(path);
        var listed = await OverData(() => ListFolder(folder, token), token);
        return listed.Entries.FirstOrDefault(e => !e.IsFolder && e.Name == name)?.Size;
    }

    async Task UseBinary(CancellationToken token)
    {
        if (binary == client) return;
        await client.Execute("TYPE I", token);
        binary = client;
    }

    /// <summary>The exact date of a file, or null when the server does not say.</summary>
    Task<DateTime?> FtpDateOf(string path, CancellationToken stop) => Use(async token =>
    {
        if (!client.HasFeature(FtpCapability.MDTM)) return (DateTime?)null;
        var reply = await client.Execute("MDTM " + OneLine(path), token);
        return reply.Success ? ReadDate(reply.Message) : null;
    }, stop);

    static DateTime? ReadDate(string text) =>
        DateTime.TryParseExact(text.Trim().Split('.')[0], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

    /// <summary>Gives a file on the server the date it has here. False when the server does not allow that.</summary>
    Task<bool> FtpSetDate(string path, DateTime utc, CancellationToken stop) => Use(async token =>
    {
        var command = client.HasFeature(FtpCapability.MFMT) ? "MFMT" : "MDTM";
        return (await client.Execute($"{command} {utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)} {OneLine(path)}", token)).Success;
    }, stop);

    /// <summary>Makes a folder, with any folders above it that are missing.</summary>
    Task FtpMakeFolder(string path, CancellationToken stop) => Use(async token =>
    {
        // Look upwards for the first folder that exists, then make the missing ones on the way back down.
        var missing = new Stack<string>();
        for (string? at = ServerPath.Clean(path); at != null; at = ServerPath.Parent(at))
        {
            if ((await client.Execute("CWD " + OneLine(at), token)).Success) break;
            missing.Push(at);
        }
        if (missing.Count == 0) return true;
        FtpReply last = default;
        foreach (var folder in missing) last = await client.Execute("MKD " + folder, token);
        if (!last.Success && !(await client.Execute("CWD " + OneLine(path), token)).Success) throw new ServerException($"The folder {path} could not be made: {last.Message}", lost: false);
        return true;
    }, stop);

    /// <summary>
    /// Sends a file, from <paramref name="start"/> onwards. Returns only once the server has read everything and
    /// confirmed it.
    /// </summary>
    Task<long> FtpUpload(string localPath, string remotePath, long start, Action<long> progress, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await using var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        file.Position = start;
        var name = OneLine(remotePath);
        // Carrying on names the exact place (REST) instead of adding to the end (APPE). After a pause or a drop, a slow
        // server may still be writing what it was sent before. Written to the same places, that does no harm.
        await UseBinary(token);
        var sending = await OpenData(client, "STOR " + name, start, token);
        try
        {
            var buffer = new byte[Chunk];
            var done = start;
            int count;
            while ((count = await file.ReadAsync(buffer, token)) > 0)
            {
                await sending.WriteAsync(buffer.AsMemory(0, count), token);
                await Speed.Take(count, token);
                done += count;
                progress(done);
            }
            await sending.FlushAsync(token);
            await FinishSending(sending, token);
            await Confirm(sending, token);
            return done;
        }
        catch
        {
            await Abandon(sending);
            throw;
        }
    }, token), stop);

    /// <summary>Fetches a file, from <paramref name="start"/> onwards, and waits for the server to confirm it.</summary>
    Task<long> FtpDownload(string remotePath, string localPath, long start, Action<long> progress, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await using var file = new FileStream(localPath, start > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.Asynchronous);
        file.Position = start;
        var opened = await client.OpenRead(OneLine(remotePath), FtpDataType.Binary, start, -1, token);
        var fetching = (FtpDataStream)opened;
        try
        {
            var buffer = new byte[Chunk];
            var done = start;
            int count;
            while ((count = await fetching.ReadAsync(buffer, token)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, count), token);
                await Speed.Take(count, token);
                done += count;
                progress(done);
            }
            await Confirm(fetching, token);
            return done;
        }
        catch
        {
            await Abandon(fetching);
            throw;
        }
    }, token), stop);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OpenDataStreamAsync")]
    static extern Task<FtpDataStream> OpenData(AsyncFtpClient client, string command, long restart, CancellationToken token);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_stream")] static extern ref FtpSocketStream? ControlOf(BaseFtpClient client);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_socket")] static extern ref Socket? SocketOf(FtpSocketStream stream);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_sslStream")] static extern ref FtpSslStream? SecureOf(FtpSocketStream stream);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_customStream")] static extern ref IFtpStream? CustomOf(FtpSocketStream stream);

    /// <summary>
    /// Says "that was all" and then waits for the server to hang up, which it does once it has read the lot.
    /// The toolkit would hang up at once instead. Anything still on its way could then be thrown away, by Windows
    /// or by a filter such as AdGuard.
    /// </summary>
    static async Task FinishSending(FtpDataStream stream, CancellationToken token)
    {
        if (SocketOf(stream) is not Socket socket) return;
        try
        {
            if (SecureOf(stream) is FtpSslStream secure) await secure.ShutdownAsync();
            else CustomOf(stream)?.Dispose(); // sends the secure goodbye and leaves the socket open
            socket.Shutdown(SocketShutdown.Send);

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(token);
            patience.CancelAfter(TimeSpan.FromSeconds(60));
            var ignored = new byte[4096];
            while (await socket.ReceiveAsync(ignored, patience.Token) > 0) { }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { } // the reply below decides
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Closes the file connection and insists on the server's "complete" reply. The toolkit lets a missing one pass.</summary>
    async Task Confirm(FtpDataStream stream, CancellationToken token)
    {
        client.LastReplies = null; // so that an older reply cannot be mistaken for this one
        client.Config.ReadTimeout = 120000; // a server may still be writing a big file to its disk
        // That long wait is cut short if the server hangs up meanwhile, as when it is switched off.
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(token);
        var gone = false;
        var watcher = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(1000, watch.Token);
                if (!HungUp()) continue;
                gone = true;
                watch.Cancel();
                return;
            }
        });
        try { await stream.CloseAsync(watch.Token); }
        catch (OperationCanceledException) when (gone) { throw new IOException("The server hung up"); }
        finally
        {
            watch.Cancel();
            client.Config.ReadTimeout = Patience;
            try { await watcher; } catch (OperationCanceledException) { }
        }
        var last = client.LastReply;
        if (last.Type != FtpResponseType.PositiveCompletion)
            throw new TimeoutException("The server never confirmed the file");
    }

    /// <summary>Whether the server has closed the login's own connection: it reads as ready, with nothing to read.</summary>
    bool HungUp()
    {
        try { return ControlOf(client) is not FtpSocketStream control || SocketOf(control) is not Socket socket || socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0; }
        catch (Exception e) when (e is ObjectDisposedException or SocketException) { return true; }
    }

    static async Task Abandon(FtpDataStream stream)
    {
        try { await stream.CloseAsync(new CancellationToken(true)); }
        catch (Exception e) when (e is OperationCanceledException or IOException or FluentFTP.Exceptions.FtpException or SocketException or ObjectDisposedException or TimeoutException or InvalidOperationException) { }
    }

    static string OneLine(string path) => path.IndexOfAny(['\r', '\n']) < 0 ? path : throw new ServerException("That name has a line break in it, which FTP cannot carry", lost: false);
}
