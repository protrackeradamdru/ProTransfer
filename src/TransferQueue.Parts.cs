namespace ProTransfer;

enum PartState { Waiting, Working, Done }

/// <summary>One stretch of a big file, sent or fetched over a connection of its own.</summary>
sealed class Part
{
    public required long From, Length;
    /// <summary>Bytes of this part that are across.</summary>
    public long Done;
    public PartState State;
}

enum Outcome { Moved, Skipped, Split }

/// <summary>A file to work on, or one part of a big file.</summary>
readonly record struct Job(QueueItem Item, Part? Part);

/// <summary>One big file in parts, over several connections at once.</summary>
sealed partial class TransferQueue
{
    /// <summary>No part is smaller than this. A file goes in parts only when there is room for two.</summary>
    const long SmallestPart = 16L * 1024 * 1024;

    /// <summary>How many files or parts are ready to go for a site, counting no further than <paramref name="most"/>. Only while holding the list.</summary>
    int Waiting(Site site, int most)
    {
        var count = 0;
        foreach (var item in items)
        {
            if (item.Site.Id != site.Id) continue;
            if (item.State == ItemState.Waiting) count++;
            else if (item.State == ItemState.Working && !item.Failing && item.Parts != null) count += item.Parts.Count(p => p.State == PartState.Waiting);
            if (count >= most) return most;
        }
        return count;
    }

    /// <summary>A part goes back to wait for another go. Only while holding the list.</summary>
    static void PartBack(QueueItem item, Part part)
    {
        part.State = PartState.Waiting;
        if (!item.Upload) return;
        // What was sent may not all have reached the server's disk, so an upload part starts again from its beginning.
        item.Done -= part.Done;
        part.Done = 0;
    }

    /// <summary>Decides whether a file goes in parts, and gets it ready if so.</summary>
    async Task<bool> StartSplit(QueueItem item, long size, DateTime? date, ServerSession link, Crew crew, Shift shift)
    {
        int count;
        lock (items)
        {
            var limit = crew.Borrowed ? 1 : Math.Max(1, threadsFor(crew.Site) - crew.Lost);
            count = (int)Math.Min(limit, size / SmallestPart);
        }
        if (count < 2 || (item.Upload ? crew.SplitUploads : crew.SplitDownloads) == false) return false;

        var stop = shift.Stop;
        var temp = item.TempPath;
        var parts = new List<Part>();
        long first;
        try
        {
            if (item.Upload)
            {
                // The first and last byte go first. That makes a file of the full size, and shows whether this server
                // takes data at any place in a file. The first byte goes alone because writing from the very start
                // empties the file, which must never happen once parts are arriving.
                var edges = new byte[2];
                await using (var file = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await file.ReadExactlyAsync(edges.AsMemory(0, 1), stop);
                    file.Position = size - 1;
                    await file.ReadExactlyAsync(edges.AsMemory(1, 1), stop);
                }
                await link.WriteAt(temp, 0, [edges[0]], stop);
                // Many servers let only one connection write to a file at a time, which would make parts wait in turn.
                var together = crew.SplitUploads == true || await link.WriteAtWhile(temp, size - 1, [edges[1]], () => SecondWriter(crew.Site, temp, stop), stop);
                if (crew.SplitUploads == true) await link.WriteAt(temp, size - 1, [edges[1]], stop);
                if (!together) throw new ServerException("it lets only one connection at a time write to a file", lost: false);
                if (await link.SizeOf(temp, stop) != size) throw new ServerException("the test piece did not land in place", lost: false);
                parts.Add(new Part { From = 0, Length = 1, Done = 1, State = PartState.Done });
                first = 1;
                crew.SplitUploads = true;
            }
            else
            {
                // Fetching the last byte shows whether this server can start part way into a file.
                if ((await link.ReadFrom(item.RemotePath, size - 1, stop)).Length != 1) throw new ServerException("the test piece was the wrong size", lost: false);
                await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) file.SetLength(size);
                first = 0;
                crew.SplitDownloads = true;
            }
        }
        catch (ServerException e) when (!e.Lost)
        {
            if (item.Upload)
            {
                crew.SplitUploads = false;
                await link.DeleteQuietly(temp, stop);
            }
            else crew.SplitDownloads = false;
            log($"This server does not allow {(item.Upload ? "sending" : "fetching")} one file in parts ({e.Message}), so whole files are {(item.Upload ? "sent" : "fetched")}", LogKind.Command);
            return false;
        }

        var each = (size - first + count - 1) / count;
        for (var from = first; from < size; from += each) parts.Add(new Part { From = from, Length = Math.Min(each, size - from) });
        lock (items)
        {
            item.KeepDate = date;
            item.Done = item.From = parts.Sum(p => p.Done);
            item.Clock.Restart();
            item.Parts = parts;
            Changed(); // the other connections can join in now
        }
        log($"{(item.Upload ? "Sending" : "Fetching")} {item.Name} in {count} parts", LogKind.Command);
        return true;
    }

    /// <summary>Whether a second login can write to a file while the first one has it open. Part 0 rewrites the byte used.</summary>
    async Task<bool> SecondWriter(Site site, string temp, CancellationToken stop)
    {
        var helper = makeSession(site, 0);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        patience.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await helper.Connect(patience.Token);
            await helper.WriteAt(temp, 1, [0], patience.Token);
            await helper.Disconnect();
            return true;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; } // left waiting its turn
        catch (ServerException) { return false; }
        finally { helper.Dispose(); }
    }

    /// <summary>A file left part way when the queue was paused or stopped. Null means it has to start again.</summary>
    async Task<Outcome?> CarryOnSplit(QueueItem item, ServerSession link, Shift shift)
    {
        var there = item.Upload ? await link.SizeOf(item.TempPath, shift.Stop) : new FileInfo(item.TempPath) is { Exists: true } f ? f.Length : null;
        bool finished;
        lock (items)
        {
            finished = item.Parts!.TrueForAll(p => p.State == PartState.Done);
            if (there != item.Size)
            {
                item.Parts = null; // something changed it meanwhile, so nothing in it can be trusted
                item.Done = item.From = 0;
                return null;
            }
            if (!finished) // carrying on after a pause; finished ones keep their times for the log
            {
                item.Done = item.From = item.Parts.Sum(p => p.Done);
                item.Clock.Restart();
            }
            Changed();
        }
        return finished ? await Complete(item, link, shift) : Outcome.Split;
    }

    async Task<Outcome> DoPart(QueueItem item, Part part, ServerSession link, Shift shift)
    {
        var start = part.Done;
        void Report(long now)
        {
            var news = start + now - part.Done;
            Interlocked.Add(ref arrivedBytes, news);
            Interlocked.Add(ref item.Done, news);
            part.Done = start + now;
        }
        var from = part.From + start;
        var length = part.Length - start;
        var done = await Watched(() => part.Done, shift.Stop, token => item.Upload
            ? link.UploadPart(item.LocalPath, item.TempPath, from, length, Report, token)
            : link.DownloadPart(item.RemotePath, item.TempPath, from, length, part.From + part.Length == item.Size, Report, token));
        if (done != length) throw new IOException($"A part came to {done} bytes instead of {length}");

        lock (items)
        {
            part.State = PartState.Done;
            // With every part across, the file goes back in the queue once more, to be checked and named.
            if (!SettleFailing(item, shift) && !item.Failing && item.Parts!.TrueForAll(p => p.State == PartState.Done)) item.State = ItemState.Waiting;
            Changed();
        }
        return Outcome.Split;
    }

    /// <summary>A part could not be done, so the file fails once its other parts have stopped.</summary>
    void PartFailed(QueueItem item, Part part, Shift shift)
    {
        lock (items)
        {
            PartBack(item, part);
            item.Failing = true;
            SettleFailing(item, shift);
            Changed();
        }
    }

    /// <summary>Fails a failing file once none of its parts is still going. Only while holding the list.</summary>
    bool SettleFailing(QueueItem item, Shift shift)
    {
        if (!item.Failing || item.State != ItemState.Working || item.Parts!.Exists(p => p.State == PartState.Working)) return false;
        Interlocked.Increment(ref shift.Failed);
        Finish(item, ItemState.Failed);
        return true;
    }

    /// <summary>Every part is across. Checks the whole file, then gives it its real name and date.</summary>
    async Task<Outcome> Complete(QueueItem item, ServerSession link, Shift shift)
    {
        var stop = shift.Stop;
        var size = item.Size;
        var count = item.Parts!.Count(p => p.From > 0 || p.Length > 1);
        long? arrived = item.Upload ? await link.SizeOf(item.TempPath, stop) : new FileInfo(item.TempPath).Length;
        if (arrived != size) Wrong($"The size is wrong after the transfer: {size} bytes expected, {arrived ?? 0} arrived");

        // Where the server can say what is in the file, both ends are compared byte for byte.
        var remote = item.Upload ? item.TempPath : item.RemotePath;
        var local = item.Upload ? item.LocalPath : item.TempPath;
        if (await link.Hash(remote, stop) is FluentFTP.FtpHash hash)
        {
            if (!await Task.Run(() => hash.Verify(local), stop)) Wrong("The file is different at the two ends after the transfer");
            log($"Checked: {item.Name} is the same at both ends ({hash.Algorithm})", LogKind.Command);
        }

        var date = item.KeepDate;
        if (item.Upload)
        {
            await link.Replace(item.TempPath, item.RemotePath, stop);
            if (date is DateTime keep && !await link.SetDate(item.RemotePath, keep, stop)) date = DateTime.UtcNow;
        }
        else
        {
            File.Move(item.TempPath, item.LocalPath, overwrite: true);
            if (date is DateTime keep) File.SetLastWriteTimeUtc(item.LocalPath, keep);
        }

        var time = item.Clock.Elapsed;
        var bytes = size - item.From;
        var rate = time.TotalSeconds > 0.0005 ? $" ({Display.Size((long)(bytes / time.TotalSeconds))}/s)" : "";
        log($"{(item.Upload ? "Upload" : "Download")}: {item.Name} {Display.Size(bytes)} in {time.TotalSeconds:0.00} seconds{rate}, in {count} parts", LogKind.Finished);
        lock (items) item.Parts = null;
        var folder = item.Upload ? ServerPath.Split(item.RemotePath).Folder : Path.GetDirectoryName(item.LocalPath)!;
        Arrived?.Invoke(item.Upload, folder, new Entry(item.Upload ? ServerPath.Split(item.RemotePath).Name : Path.GetFileName(item.LocalPath),
            item.Upload ? item.RemotePath : item.LocalPath, false, size, date?.ToLocalTime()));
        return Outcome.Moved;

        void Wrong(string problem)
        {
            lock (items)
            {
                item.Parts = null; // next time it starts again from nothing
                item.Done = item.From = 0;
            }
            throw new IOException(problem);
        }
    }
}
