using System.Diagnostics;

namespace ProTransfer;

enum ItemState { Waiting, Working, Failed }

/// <summary>One file to send or fetch, or one folder to make.</summary>
sealed class QueueItem
{
    public required bool Upload { get; init; }
    public required string LocalPath { get; init; }
    public required string RemotePath { get; init; }
    public required Site Site { get; init; }
    /// <summary>The folder on show when this was queued. It exists, so only folders below it may need making.</summary>
    public required string BaseFolder { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; set; }
    public ItemState State { get; set; } = ItemState.Waiting;
    /// <summary>Some of it has gone across, so it carries on from there without asking.</summary>
    public bool Started { get; set; }

    /// <summary>Why it failed, when it did.</summary>
    public string Problem { get; set; } = "";

    public string Target => Upload ? RemotePath : LocalPath;
    public string Remark => State == ItemState.Failed ? Problem : Upload ? $"Upload to {Site.Name}" : $"Download from {Site.Name}";
    public string Source => Upload ? LocalPath : RemotePath;
    public string Name => Upload ? Path.GetFileName(LocalPath) : ServerPath.Split(RemotePath).Name;
}

sealed record ExistsQuestion(string Name, bool Upload, long SourceSize, DateTime? SourceDate, long TargetSize, DateTime? TargetDate)
{
    public bool CanResume => TargetSize < SourceSize;
}

/// <param name="Choice">Null means stop the queue here.</param>
sealed record ExistsAnswer(WhenExists? Choice, bool ForAll);

/// <summary>A picture of how things stand, for the bar along the bottom.</summary>
readonly record struct Progress(bool Running, string Doing, long Done, long Size, double Speed, TimeSpan Elapsed, TimeSpan? Remaining, TimeSpan? Queue);

/// <summary>Works through the queue, one file at a time. No window code here, so it can be tested on its own.</summary>
sealed class TransferQueue
{
    /// <summary>Counted as extra for every file, because starting each one takes time however small it is.</summary>
    const long PerFile = 100_000;

    readonly List<QueueItem> items = [];
    readonly Func<Site, ServerSession> makeSession;
    readonly Func<Site, ServerSession?> findOpenSession;
    readonly Action<string, LogKind> log;
    readonly Func<ExistsQuestion, ExistsAnswer> ask;
    CancellationTokenSource? running;

    QueueItem? current;
    long currentDone, currentFrom, weightDone, weightLeft;
    double speed;
    readonly Stopwatch currentClock = new(), runClock = new();

    /// <summary>A file or folder has arrived: on the server or not, the folder it is in, and how it looks there.</summary>
    public event Action<bool, string, Entry>? Arrived;
    /// <summary>Goes up whenever the list changes.</summary>
    public int Version { get; private set; }
    public bool IsRunning => running != null;

    /// <param name="findOpenSession">The connection already used for browsing, for servers that allow only one.</param>
    public TransferQueue(Func<Site, ServerSession> makeSession, Func<Site, ServerSession?> findOpenSession, Action<string, LogKind> log, Func<ExistsQuestion, ExistsAnswer> ask)
    {
        this.makeSession = makeSession;
        this.findOpenSession = findOpenSession;
        this.log = log;
        this.ask = ask;
    }

    // ---- the list ----

    public int Count { get { lock (items) return items.Count; } }
    public QueueItem? At(int index) { lock (items) return index >= 0 && index < items.Count ? items[index] : null; }

    public void Add(IReadOnlyCollection<QueueItem> more)
    {
        lock (items)
        {
            items.AddRange(more);
            weightLeft += more.Sum(Weight);
            Version++;
        }
    }

    /// <summary>Takes items out, apart from one that is on its way.</summary>
    public void Remove(IReadOnlyCollection<int> places)
    {
        lock (items)
        {
            foreach (var place in places.OrderDescending())
            {
                if (place >= items.Count || items[place].State == ItemState.Working) continue;
                if (items[place].State == ItemState.Waiting) weightLeft -= Weight(items[place]);
                items.RemoveAt(place);
            }
            Version++;
        }
    }

    static long Weight(QueueItem item) => item.Size + PerFile;

    // ---- running ----

    /// <summary>Starts, or does nothing when already running. Files that failed before get another go.</summary>
    public Task Start()
    {
        CancellationTokenSource mine;
        lock (items)
        {
            if (running != null) return Task.CompletedTask;
            foreach (var item in items) item.State = ItemState.Waiting;
            if (items.Count == 0) return Task.CompletedTask;
            weightDone = 0;
            weightLeft = items.Sum(Weight);
            Version++;
            mine = running = new CancellationTokenSource();
        }
        runClock.Restart();
        return Task.Run(() => Run(mine));
    }

    /// <summary>Stops where it is. The file on its way carries on from there next time.</summary>
    public void Pause() { lock (items) running?.Cancel(); }

    async Task Run(CancellationTokenSource mine)
    {
        var stop = mine.Token;
        ServerSession? link = null;
        var borrowed = false;
        WhenExists? ruleForAll = null;
        var made = new HashSet<string>();
        int moved = 0, skipped = 0, failed = 0;
        var retried = false;
        try
        {
            while (Next() is QueueItem item)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    if (link == null || !link.IsConnected || link.Site.Id != item.Site.Id)
                    {
                        if (link != null && !borrowed) await link.Disconnect();
                        made.Clear();
                        (link, borrowed) = await Open(item.Site, stop);
                    }
                    var (went, rule) = await Process(item, link, made, ruleForAll ?? item.Site.WhenExists, stop);
                    if (rule != null) ruleForAll = rule;
                    if (went) moved++; else skipped++;
                    Finish(item, ItemState.Waiting);
                    retried = false;
                }
                catch (ServerException e) when (e.Lost && !retried)
                {
                    // One fresh login is tried. Anything more comes with a later piece.
                    retried = true;
                    log($"{item.Name}: {e.Message}. Trying once more", LogKind.Problem);
                    lock (items) item.State = ItemState.Waiting;
                }
                catch (ServerException e) when (e.Lost)
                {
                    log($"{item.Name}: {e.Message}. The queue has stopped", LogKind.Problem);
                    lock (items) item.State = ItemState.Waiting;
                    return;
                }
                catch (Exception e) when (e is ServerException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    log($"{item.Name}: {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem);
                    failed++;
                    item.Problem = e.Message.ReplaceLineEndings(" ");
                    Finish(item, ItemState.Failed);
                    retried = false;
                }
            }
            var parts = new List<string> { $"{moved} done" };
            if (skipped > 0) parts.Add($"{skipped} skipped");
            if (failed > 0) parts.Add($"{failed} failed and left in the queue");
            log("Queue finished: " + string.Join(", ", parts), failed > 0 ? LogKind.Problem : LogKind.Finished);
        }
        catch (OperationCanceledException) { log("Queue paused", LogKind.Command); }
        finally
        {
            lock (items)
            {
                foreach (var item in items) if (item.State == ItemState.Working) item.State = ItemState.Waiting;
                current = null;
                running = null;
                Version++;
            }
            currentClock.Stop();
            runClock.Stop();
            if (link != null && !borrowed) await link.Disconnect();
            mine.Dispose();
        }
    }

    QueueItem? Next()
    {
        lock (items)
        {
            current = items.Find(i => i.State == ItemState.Waiting);
            currentDone = currentFrom = 0;
            speed = 0;
            currentClock.Restart();
            if (current != null) current.State = ItemState.Working;
            Version++;
            return current;
        }
    }

    void Finish(QueueItem item, ItemState state)
    {
        lock (items)
        {
            weightDone += Weight(item);
            weightLeft -= Weight(item);
            if (state == ItemState.Failed) item.State = state;
            else items.Remove(item);
            Version++;
        }
    }

    /// <summary>A login of its own, so folders can still be browsed meanwhile. Some servers allow only one, and then it is shared.</summary>
    async Task<(ServerSession, bool Borrowed)> Open(Site site, CancellationToken stop)
    {
        var fresh = makeSession(site);
        try
        {
            await fresh.Connect(stop);
            return (fresh, false);
        }
        catch (ServerException e)
        {
            fresh.Dispose();
            if (findOpenSession(site) is not { IsConnected: true } open) throw;
            log($"A second login was not possible ({e.Message}), so the first one is shared", LogKind.Command);
            return (open, true);
        }
    }

    // ---- one item ----

    /// <returns>Whether anything went across, and a choice to use for the rest of the queue.</returns>
    async Task<(bool Went, WhenExists? ForAll)> Process(QueueItem item, ServerSession link, HashSet<string> made, WhenExists rule, CancellationToken stop)
    {
        if (item.IsFolder)
        {
            await EnsureFolder(item, item.Upload ? item.RemotePath : item.LocalPath, link, made, stop);
            return (true, null);
        }
        await EnsureFolder(item, item.Upload ? ServerPath.Split(item.RemotePath).Folder : Path.GetDirectoryName(item.LocalPath)!, link, made, stop);

        long size;
        DateTime? date;
        long? there;
        if (item.Upload)
        {
            var file = new FileInfo(item.LocalPath);
            if (!file.Exists) throw new IOException("The file is no longer there");
            (size, date) = (file.Length, file.LastWriteTimeUtc);
            there = await link.SizeOf(item.RemotePath, stop);
        }
        else
        {
            size = await link.SizeOf(item.RemotePath, stop) ?? throw new IOException("The file is no longer on the server");
            date = await link.DateOf(item.RemotePath, stop);
            var file = new FileInfo(item.LocalPath);
            there = file.Exists ? file.Length : null;
        }
        Resize(item, size);

        WhenExists? forAll = null;
        long start = 0;
        if (there is long target)
        {
            if (item.Started && target <= size) start = target; // ours, from before
            else
            {
                var choice = rule;
                if (choice == WhenExists.Resume && target > size) choice = WhenExists.Ask; // nothing to carry on from
                if (choice == WhenExists.Ask)
                {
                    var targetDate = item.Upload ? await link.DateOf(item.RemotePath, stop) : File.GetLastWriteTimeUtc(item.LocalPath);
                    currentClock.Stop();
                    runClock.Stop();
                    var answer = ask(new ExistsQuestion(item.Name, item.Upload, size, date, target, targetDate));
                    currentClock.Start();
                    runClock.Start();
                    if (answer.Choice is not WhenExists chosen) throw new OperationCanceledException();
                    choice = chosen;
                    if (answer.ForAll) forAll = chosen;
                }
                if (choice == WhenExists.Skip || (choice == WhenExists.Resume && target == size))
                {
                    if (target == size) log($"Skipped: {item.Name} is already there", LogKind.Command);
                    else log($"Skipped: {item.Name}. The sizes differ: {Display.Size(size)} here to copy, {Display.Size(target)} already there", LogKind.Problem);
                    return (false, forAll);
                }
                if (choice == WhenExists.Resume) start = target;
            }
        }

        lock (items) { currentDone = currentFrom = start; speed = 0; currentClock.Restart(); }
        var wholeAlready = item.Started && there == size;
        if (!wholeAlready)
        {
            item.Started = true;
            long done;
            try { done = await Move(start); }
            catch (ServerException e) when (!e.Lost && start > 0 && currentDone == start)
            {
                log("This server does not allow carrying on part way, so the whole file is sent again", LogKind.Command);
                lock (items) { start = currentDone = currentFrom = 0; currentClock.Restart(); }
                done = await Move(0);
            }

            async Task<(long, long?)> Measure() => (item.Upload ? done : size,
                item.Upload ? await link.SizeOf(item.RemotePath, stop) : new FileInfo(item.LocalPath).Length);

            Task<long> Move(long from) => item.Upload
                ? link.Upload(item.LocalPath, item.RemotePath, from, Reporter(), stop)
                : link.Download(item.RemotePath, item.LocalPath, from, Reporter(), stop);

            // The same file must now be at both ends.
            var (expected, arrived) = await Measure();
            if (arrived != expected && start > 0)
            {
                log($"{item.Name} does not add up after carrying on, so the whole file is sent again", LogKind.Command);
                lock (items) { start = currentDone = currentFrom = 0; currentClock.Restart(); }
                done = await Move(0);
                (expected, arrived) = await Measure();
            }
            if (arrived != expected)
            {
                item.Started = false; // something is off, so next time it asks instead of carrying on
                throw new IOException($"The size is wrong after the transfer: {expected} bytes expected, {arrived ?? 0} arrived");
            }
        }
        var time = currentClock.Elapsed;

        if (date is DateTime keep)
        {
            if (!item.Upload) File.SetLastWriteTimeUtc(item.LocalPath, keep);
            else if (!await link.SetDate(item.RemotePath, keep, stop)) date = DateTime.UtcNow; // the server's log line says why
        }

        var bytes = size - start;
        var rate = time.TotalSeconds > 0.0005 ? $" ({Display.Size((long)(bytes / time.TotalSeconds))}/s)" : "";
        log($"{(item.Upload ? "Upload" : "Download")}: {item.Name} {Display.Size(bytes)} in {time.TotalSeconds:0.00} seconds{rate}", LogKind.Finished);

        var folder = item.Upload ? ServerPath.Split(item.RemotePath).Folder : Path.GetDirectoryName(item.LocalPath)!;
        Arrived?.Invoke(item.Upload, folder, new Entry(item.Upload ? ServerPath.Split(item.RemotePath).Name : Path.GetFileName(item.LocalPath),
            item.Upload ? item.RemotePath : item.LocalPath, false, size, date?.ToLocalTime()));
        return (true, forAll);
    }

    async Task EnsureFolder(QueueItem item, string folder, ServerSession link, HashSet<string> made, CancellationToken stop)
    {
        if (folder == item.BaseFolder || !made.Add(folder)) return;
        if (!item.Upload) Directory.CreateDirectory(folder);
        else
        {
            try { await link.MakeFolder(folder, stop); }
            catch { made.Remove(folder); throw; }
        }
        // Only the folder right below the one on show is news to the panel.
        var parent = item.Upload ? ServerPath.Split(folder).Folder : Path.GetDirectoryName(folder);
        if (parent == item.BaseFolder)
            Arrived?.Invoke(item.Upload, parent, new Entry(item.Upload ? ServerPath.Split(folder).Name : Path.GetFileName(folder), folder, true, 0, DateTime.Now));
    }

    void Resize(QueueItem item, long size)
    {
        lock (items)
        {
            weightLeft += size - item.Size;
            item.Size = size;
        }
    }

    /// <summary>Takes the running byte count and works out a steady speed from the last few moments.</summary>
    Action<long> Reporter()
    {
        var clock = Stopwatch.StartNew();
        long lastBytes = currentDone;
        return done =>
        {
            currentDone = done;
            var seconds = clock.Elapsed.TotalSeconds;
            if (seconds < 0.5) return;
            var now = (done - lastBytes) / seconds;
            speed = speed == 0 ? now : speed * 0.7 + now * 0.3;
            lastBytes = done;
            clock.Restart();
        };
    }

    public Progress Snapshot()
    {
        lock (items)
        {
            if (current is not QueueItem item) return default;
            var elapsed = currentClock.Elapsed;
            var done = Math.Min(currentDone, item.Size);
            var rate = speed > 0 ? speed : elapsed.TotalSeconds > 0.2 ? (done - currentFrom) / elapsed.TotalSeconds : 0;
            TimeSpan? remaining = rate > 1 ? TimeSpan.FromSeconds((item.Size - done) / rate) : null;

            double through = weightDone + (done - currentFrom), left = Math.Max(0, weightLeft - done);
            TimeSpan? queue = through > PerFile && runClock.Elapsed.TotalSeconds > 1 ? TimeSpan.FromSeconds(Math.Min(runClock.Elapsed.TotalSeconds * left / through, 3.6e6)) : null;
            var last = weightLeft <= Weight(item);
            if (remaining is TimeSpan r && (last || queue == null || queue < r)) queue = r;
            var doing = item.IsFolder ? $"Making folder {item.Name}" : $"{(item.Upload ? "Sending" : "Fetching")} {item.Name}";
            return new Progress(running != null, doing, done, item.Size, rate, elapsed, remaining, queue);
        }
    }
}

/// <summary>Turns chosen files and folders into queue items, looking inside folders.</summary>
static class Collector
{
    const int Batch = 500, Deepest = 64;

    public static async Task Uploads(IEnumerable<Entry> chosen, string localFolder, string remoteFolder, Site site, Action<List<QueueItem>> add, Action<string, LogKind> log, CancellationToken stop)
    {
        var found = new List<QueueItem>();
        foreach (var entry in chosen) Walk(entry.FullPath, entry.IsFolder, ServerPath.Join(remoteFolder, entry.Name), 0);
        add(found);
        await Task.CompletedTask;

        void Walk(string path, bool isFolder, string target, int depth)
        {
            stop.ThrowIfCancellationRequested();
            found.Add(new QueueItem { Upload = true, LocalPath = path, RemotePath = target, Site = site, BaseFolder = remoteFolder, IsFolder = isFolder, Size = isFolder ? 0 : new FileInfo(path) is { Exists: true } f ? f.Length : 0 });
            if (found.Count >= Batch) { add(found); found = []; }
            if (!isFolder || depth >= Deepest) return;
            List<Entry> inside;
            try { inside = Folders.Read(path).Entries; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"Left out {path}: {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem);
                return;
            }
            Folders.Sort(inside, SortBy.Name, false);
            foreach (var child in inside.OrderBy(c => c.IsFolder)) // files first, then folders
            {
                if (child.IsFolder && new DirectoryInfo(child.FullPath).LinkTarget != null) continue; // a link could lead round in a circle
                Walk(child.FullPath, child.IsFolder, ServerPath.Join(target, child.Name), depth + 1);
            }
        }
    }

    public static async Task Downloads(IEnumerable<Entry> chosen, string localFolder, string remoteFolder, ServerSession server, Action<List<QueueItem>> add, Action<string, LogKind> log, CancellationToken stop)
    {
        var site = server.SiteForMore;
        var found = new List<QueueItem>();
        foreach (var entry in chosen) await Walk(entry, Path.Combine(localFolder, SafeName(entry.Name)), 0);
        add(found);

        async Task Walk(Entry entry, string target, int depth)
        {
            stop.ThrowIfCancellationRequested();
            var isFolder = entry.IsFolder;
            var size = entry.Size;
            if (entry.IsLink && await server.SizeOf(entry.FullPath, stop) is long linked) (isFolder, size) = (false, linked); // a link to a file
            else if (entry.IsLink && depth > 0) return; // a link to a folder could lead round in a circle
            found.Add(new QueueItem { Upload = false, LocalPath = target, RemotePath = entry.FullPath, Site = site, BaseFolder = localFolder, IsFolder = isFolder, Size = size });
            if (found.Count >= Batch) { add(found); found = []; }
            if (!isFolder || depth >= Deepest) return;
            List<Entry> inside;
            try { inside = (await server.List(entry.FullPath, stop)).Entries; }
            catch (ServerException e) when (!e.Lost)
            {
                log($"Left out {entry.FullPath}: {e.Message}", LogKind.Problem);
                return;
            }
            Folders.Sort(inside, SortBy.Name, false);
            foreach (var child in inside.OrderBy(c => c.IsFolder)) await Walk(child, Path.Combine(target, SafeName(child.Name)), depth + 1);
        }
    }

    static readonly char[] NotInWindows = [.. "<>:\"/\\|?*", .. Enumerable.Range(0, 32).Select(i => (char)i)];
    static readonly HashSet<string> Reserved = new(["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A name from a server, made fit for Windows. It can also never point outside the folder it is meant for,
    /// whatever the server says.
    /// </summary>
    public static string SafeName(string name)
    {
        var safe = string.Concat(name.Select(c => NotInWindows.Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (safe.Length == 0) safe = "_";
        return Reserved.Contains(safe.Split('.')[0]) ? "_" + safe : safe;
    }
}
