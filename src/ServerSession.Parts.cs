using FluentFTP;
using FluentFTP.Exceptions;
using FluentFTP.Streams;

namespace ProTransfer;

/// <summary>Sending and fetching pieces of a file, for one big file over several connections at once.</summary>
sealed partial class ServerSession
{
    /// <summary>Writes a few bytes at an exact place in a file on the server, making the file if needed.</summary>
    Task FtpWriteAt(string path, long offset, byte[] data, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await UseBinary(token);
        var sending = await OpenData(client, "STOR " + OneLine(path), offset, token);
        try
        {
            await sending.WriteAsync(data, token);
            await sending.FlushAsync(token);
            await FinishSending(sending, token);
            await Confirm(sending, token);
        }
        catch
        {
            await Abandon(sending);
            throw;
        }
        return true;
    }, token), stop);

    /// <summary>
    /// Like <see cref="WriteAt"/>, but runs <paramref name="meanwhile"/> while the file is held open for writing,
    /// and gives back what that returned.
    /// </summary>
    Task<bool> FtpWriteAtWhile(string path, long offset, byte[] data, Func<Task<bool>> meanwhile, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await UseBinary(token);
        var sending = await OpenData(client, "STOR " + OneLine(path), offset, token);
        try
        {
            var result = await meanwhile();
            await sending.WriteAsync(data, token);
            await sending.FlushAsync(token);
            await FinishSending(sending, token);
            await Confirm(sending, token);
            return result;
        }
        catch
        {
            await Abandon(sending);
            throw;
        }
    }, token), stop);

    /// <summary>Reads a file on the server from <paramref name="offset"/> to its end.</summary>
    Task<byte[]> FtpReadFrom(string path, long offset, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await UseBinary(token);
        var fetching = await OpenData(client, "RETR " + OneLine(path), offset, token);
        try
        {
            using var kept = new MemoryStream();
            await fetching.CopyToAsync(kept, token);
            await Confirm(fetching, token);
            return kept.ToArray();
        }
        catch
        {
            await Abandon(fetching);
            throw;
        }
    }, token), stop);

    /// <summary>Sends <paramref name="length"/> bytes of a file, from <paramref name="from"/>, into the same place on the server.</summary>
    Task<long> FtpUploadPart(string localPath, string remotePath, long from, long length, Action<long> progress, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await using var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        file.Position = from;
        await UseBinary(token);
        var sending = await OpenData(client, "STOR " + OneLine(remotePath), from, token);
        try
        {
            var buffer = new byte[Chunk];
            long done = 0;
            while (done < length)
            {
                var count = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - done)), token);
                if (count == 0) break; // the file got shorter; the caller sees the count is wrong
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

    /// <summary>
    /// Fetches <paramref name="length"/> bytes from <paramref name="from"/> into the same place in a local file that
    /// already has its full size. A part that does not run to the end is cut off once it has what it needs.
    /// </summary>
    Task<long> FtpDownloadPart(string remotePath, string localPath, long from, long length, bool toEnd, Action<long> progress, CancellationToken stop) => Use(token => OverData(async () =>
    {
        await using var file = new FileStream(localPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.Asynchronous);
        file.Position = from;
        await UseBinary(token);
        var fetching = await OpenData(client, "RETR " + OneLine(remotePath), from, token);
        long done = 0;
        try
        {
            var buffer = new byte[Chunk];
            while (toEnd || done < length)
            {
                var want = toEnd ? buffer.Length : (int)Math.Min(buffer.Length, length - done);
                var count = await fetching.ReadAsync(buffer.AsMemory(0, want), token);
                if (count == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, count), token);
                await Speed.Take(count, token);
                done += count;
                progress(done);
            }
        }
        catch
        {
            await Abandon(fetching);
            throw;
        }
        if (toEnd || done < length) await Confirm(fetching, token);
        else await CutShort(fetching, token);
        return done;
    }, token), stop);

    /// <summary>
    /// Hangs up on a file connection before the server has sent everything. Servers answer that in different ways,
    /// so the login is checked afterwards, and replaced if it is out of step.
    /// </summary>
    async Task CutShort(FtpDataStream stream, CancellationToken token)
    {
        var broken = false;
        client.Config.ReadTimeout = 10000;
        try { await stream.CloseAsync(token); }
        catch (FtpCommandException e) when (e.CompletionCode is ['2' or '4', ..]) { } // the usual answers: done, or cut off
        catch (Exception e) when (e is not OperationCanceledException) { broken = true; }
        finally { client.Config.ReadTimeout = Patience; }
        if (!broken)
        {
            try { broken = (await client.Execute("NOOP", token)).Code != "200"; }
            catch (Exception e) when (e is not OperationCanceledException) { broken = true; }
        }
        if (broken) Close(); // what was fetched is kept; the next piece of work logs in afresh
    }

    /// <summary>Renames a file, replacing one that is already there.</summary>
    Task FtpReplace(string from, string to, CancellationToken stop) => Use(async token =>
    {
        if (await Move() is not string problem) return true;
        if ((await client.Execute("DELE " + OneLine(to), token)).Success && await Move() is not string again) return true;
        throw new ServerException($"{ServerPath.Split(to).Name} could not be put in place: {problem}", lost: false);

        async Task<string?> Move()
        {
            var first = await client.Execute("RNFR " + OneLine(from), token);
            if (!first.Success) return first.Message;
            var second = await client.Execute("RNTO " + OneLine(to), token);
            return second.Success ? null : second.Message;
        }
    }, stop);

    /// <summary>Deletes a file if it is there, saying nothing either way.</summary>
    async Task FtpDeleteQuietly(string path, CancellationToken stop)
    {
        try { await Use(token => client.Execute("DELE " + OneLine(path), token), stop); }
        catch (ServerException) { }
    }

    /// <summary>The server's own check value for a file, when it can give one that can be worked out here too.</summary>
    Task<FtpHash?> FtpHash(string path, CancellationToken stop) => Use(async token =>
    {
        if (!client.HasFeature(FtpCapability.HASH)) return null;
        FtpHashAlgorithm[] wanted = [FtpHashAlgorithm.SHA256, FtpHashAlgorithm.SHA512, FtpHashAlgorithm.SHA1, FtpHashAlgorithm.MD5];
        var algorithm = wanted.FirstOrDefault(a => client.HashAlgorithms.HasFlag(a));
        if (algorithm == FtpHashAlgorithm.NONE) return null;
        client.Config.ReadTimeout = 600000; // the server reads the whole file first
        try
        {
            var hash = await client.GetChecksum(OneLine(path), algorithm, token);
            return hash.IsValid && hash.Algorithm != FtpHashAlgorithm.CRC ? hash : null;
        }
        catch (FtpException) { return null; }
        finally { client.Config.ReadTimeout = Patience; }
    }, stop);
}
