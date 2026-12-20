using FluentFTP;

namespace ProTransfer;

/// <summary>Renaming, deleting and making things on the server.</summary>
sealed partial class ServerSession
{
    static void Insist(FtpReply reply)
    {
        if (!reply.Success) throw new ServerException(reply.Message, lost: false);
    }

    async Task<bool> Exists(string path, CancellationToken token) =>
        (await client.Execute("CWD " + OneLine(path), token)).Success || await ReadSize(path, token) != null;

    /// <summary>Renames or moves. Never on top of something that is already there.</summary>
    public Task Rename(string from, string to, CancellationToken stop) => Use(async token =>
    {
        // Changing only capitals is fine: on a server that ignores them, the "other" file is the same one.
        if (!from.Equals(to, StringComparison.OrdinalIgnoreCase) && await Exists(to, token))
            throw new ServerException($"{ServerPath.Split(to).Name} is already there", lost: false);
        var first = await client.Execute("RNFR " + OneLine(from), token);
        if (first.Type != FtpResponseType.PositiveIntermediate) Insist(first);
        Insist(await client.Execute("RNTO " + OneLine(to), token));
        return true;
    }, stop);

    /// <summary>Deletes for good. A link is removed itself; whatever it points to is left alone.</summary>
    /// <returns>What could not be deleted, with the reason.</returns>
    public async Task<List<string>> Delete(Entry entry, CancellationToken stop)
    {
        var problems = new List<string>();
        await Remove(entry, 0);
        return problems;

        async Task<bool> Remove(Entry item, int depth)
        {
            stop.ThrowIfCancellationRequested();
            if (!item.IsFolder || item.IsLink) return await Try("DELE");
            var emptied = true;
            try
            {
                if (depth > 100) throw new ServerException("too many folders inside each other", lost: false);
                foreach (var child in (await List(item.FullPath, stop)).Entries) emptied &= await Remove(child, depth + 1);
                // Step out again, because some servers will not remove the folder they are standing in.
                await Use(token => client.Execute("CWD " + OneLine(ServerPath.Split(item.FullPath).Folder), token), stop);
            }
            catch (ServerException e) when (!e.Lost)
            {
                problems.Add($"{item.FullPath}: {e.Message}");
                return false;
            }
            return emptied && await Try("RMD");

            async Task<bool> Try(string command)
            {
                var reply = await Use(token => client.Execute($"{command} {OneLine(item.FullPath)}", token), stop);
                if (!reply.Success) problems.Add($"{item.FullPath}: {reply.Message}");
                return reply.Success;
            }
        }
    }

    public Task NewFolder(string path, CancellationToken stop) => Use(async token =>
    {
        if (await Exists(path, token)) throw new ServerException($"{ServerPath.Split(path).Name} is already there", lost: false);
        Insist(await client.Execute("MKD " + OneLine(path), token));
        return true;
    }, stop);

    public async Task NewFile(string path, CancellationToken stop)
    {
        if (await Use(token => Exists(path, token), stop)) throw new ServerException($"{ServerPath.Split(path).Name} is already there", lost: false);
        await Use(token => OverData(async () =>
        {
            await UseBinary(token);
            var stream = await OpenData(client, "STOR " + OneLine(path), 0, token);
            await FinishSending(stream, token);
            await Confirm(stream, token);
            return true;
        }, token), stop);
    }

    /// <param name="mode">As Linux writes it, for example 755.</param>
    public Task SetPermissions(string path, string mode, CancellationToken stop) => Use(async token =>
    {
        Insist(await client.Execute($"SITE CHMOD {mode} {OneLine(path)}", token));
        return true;
    }, stop);
}
