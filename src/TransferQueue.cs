using System.Collections.Concurrent;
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
    /// <summary>Brought back from a saved queue. The end of a part-fetched file may not have reached the disk before the PC went off.</summary>
    public bool Restored { get; init; }

    /// <summary>How far it is, where this go began, and for how long it has been going.</summary>
    public long Done, From;
    public readonly Stopwatch Clock = new();

    /// <summary>Why it failed, when it did.</summary>
    public string Problem { get; set; } = "";

    /// <summary>Replaces what is there without asking, as for a file being edited.</summary>
    public bool Replace { get; init; }

    /// <summary>How many times it has been tried again after failing.</summary>
    public int Retries { get; set; }

    /// <summary>When it goes in parts over several connections at once: the parts, and the date to give it at the end.</summary>
    public List<Part>? Parts;
    public DateTime? KeepDate;
    /// <summary>Called with the file's path once it has arrived, as for a file to open.</summary>
    public Action<string>? WhenDone;
    /// <summary>A part failed, so no more are started, and the file fails once the others have stopped.</summary>
    public bool Failing;
    /// <summary>Parts are gathered under this name, so a file that is not finished can never pass for a whole one.</summary>
    public string TempPath => (Upload ? RemotePath : LocalPath) + ".ptpart";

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

/// <summary>A picture of how things stand, for the bar along the bottom. With several files at once it is about all of them together.</summary>
readonly record struct Progress(bool Running, string Doing, long Done, long Size, double Speed, TimeSpan Elapsed, TimeSpan? Remaining, TimeSpan? Queue);

/// <summary>Works through the queue, with as many files at once as the site is set to. No window code here, so it can be tested on its own.</summary>
sealed partial class TransferQueue
{
    /// <summary>Counted as extra for every file, because starting each one takes time however small it is.</summary>
    const long PerFile = 100_000;

    readonly List<QueueItem> items = [];
    readonly Func<Site, int, ServerSession> makeSession;
    readonly Func<Site, int> threadsFor;
    readonly Func<Site, ServerSession?> findOpenSession;
    readonly Action<string, LogKind> log;
    readonly Func<ExistsQuestion, ExistsAnswer> ask;
    CancellationTokenSource? running;

    /// <summary>Replaced each time anything changes, so that whoever waits for news wakes up.</summary>
    TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long weightDone, weightLeft, sizeDone, sizeLeft;
    bool several; // more than one file was on its way at once since the start
    readonly Stopwatch runClock = new();

    /// <summary>A file or folder has arrived: on the server or not, the folder it is in, and how it looks there.</summary>
    public event Action<bool, string, Entry>? Arrived;
    /// <summary>Goes up whenever the list changes.</summary>
    public int Version { get; private set; }
    const long RefetchAfterRestore = 8L * 1024 * 1024;
    public bool IsRunning => running != null;

    /// <param name="makeSession">Gets the number of the connection, or 0 when there is only one.</param>
    /// <param name="threadsFor">How many files at once this site is set to.</param>
    /// <param name="findOpenSession">The connection already used for browsing, for servers that allow only one.</param>
    public TransferQueue(Func<Site, int, ServerSession> makeSession, Func<Site, int> threadsFor, Func<Site, ServerSession?> findOpenSession, Action<string, LogKind> log, Func<ExistsQuestion, ExistsAnswer> ask)
    {
        this.makeSession = makeSession;
        this.threadsFor = threadsFor;
        this.findOpenSession = findOpenSession;
        this.log = log;
        this.ask = ask;
    }

    // ---- the list ----

    /// <summary>Raised when a run gets to the end of the queue: not when it was paused or had to stop.</summary>
    public event Action? Finished;

    /// <summary>The program's settings, for retries and stalled transfers.</summary>
    public AppSettings Settings { get; set; } = new();

    public int Count { get { lock (items) return items.Count; } }
    public QueueItem? At(int index) { lock (items) return index >= 0 && index < items.Count ? items[index] : null; }

    public void Add(IReadOnlyCollection<QueueItem> more) => Add(more, first: false);

    /// <param name="first">Ahead of everything still waiting, as for a file to be opened straight away.</param>
    public void Add(IReadOnlyCollection<QueueItem> more, bool first)
    {
        lock (items)
        {
            if (first) items.InsertRange(Math.Max(0, items.FindLastIndex(i => i.State == ItemState.Working) + 1), more);
            else items.AddRange(more);
            weightLeft += more.Sum(Weight);
            sizeLeft += more.Sum(i => i.Size);
            Changed();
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
                if (items[place].State == ItemState.Waiting)
                {
                    weightLeft -= Weight(items[place]);
                    sizeLeft -= items[place].Size;
                }
                items.RemoveAt(place);
            }
            Changed();
        }
    }

    public enum Place { Top, Up, Down, Bottom }

    /// <summary>Moves items in the list, which is the order they go in. Returns their new places.</summary>
    public List<int> Move(IReadOnlyCollection<int> places, Place where)
    {
        lock (items)
        {
            var chosen = places.Where(p => p >= 0 && p < items.Count).Distinct().Order().ToList();
            var picked = chosen.Select(p => items[p]).ToList();
            switch (where)
            {
                case Place.Up:
                    for (var i = 0; i < chosen.Count; i++)
                        if (chosen[i] > 0 && (i == 0 || chosen[i - 1] != chosen[i] - 1))
                        {
                            (items[chosen[i] - 1], items[chosen[i]]) = (items[chosen[i]], items[chosen[i] - 1]);
                            chosen[i]--;
                        }
                    break;
                case Place.Down:
                    for (var i = chosen.Count - 1; i >= 0; i--)
                        if (chosen[i] < items.Count - 1 && (i == chosen.Count - 1 || chosen[i + 1] != chosen[i] + 1))
                        {
                            (items[chosen[i] + 1], items[chosen[i]]) = (items[chosen[i]], items[chosen[i] + 1]);
                            chosen[i]++;
                        }
                    break;
                default:
                    foreach (var item in picked) items.Remove(item);
                    if (where == Place.Top) items.InsertRange(0, picked);
                    else items.AddRange(picked);
                    break;
            }
            Changed();
            return picked.Select(i => items.IndexOf(i)).ToList();
        }
    }

    /// <summary>Puts failed items back to be tried again. Returns how many there were.</summary>
    public int Retry(IReadOnlyCollection<int> places)
    {
        lock (items)
        {
            var count = 0;
            foreach (var place in places.Where(p => p >= 0 && p < items.Count))
            {
                var item = items[place];
                if (item.State != ItemState.Failed) continue;
                (item.State, item.Failing, item.Retries, item.Problem) = (ItemState.Waiting, false, 0, "");
                if (running != null)
                {
                    weightLeft += Weight(item);
                    sizeLeft += item.Size;
                }
                count++;
            }
            Changed();
            return count;
        }
    }

    /// <summary>The places of the items that failed.</summary>
    public List<int> FailedPlaces()
    {
        lock (items) return [.. Enumerable.Range(0, items.Count).Where(i => items[i].State == ItemState.Failed)];
    }

    static long Weight(QueueItem item) => item.Size + PerFile;

    /// <summary>Only while holding the list.</summary>
    void Changed()
    {
        Version++;
        var news = changed;
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        news.TrySetResult();
    }

    // ---- running ----

    /// <summary>Starts, or does nothing when already running. Files that failed before get another go, unless told otherwise.</summary>
    public Task Start() => Start(retryFailed: true);

    public Task Start(bool retryFailed)
    {
        ProTransfer.Speed.Reset();
        CancellationTokenSource mine;
        lock (items)
        {
            if (running != null) return Task.CompletedTask;
            foreach (var item in items)
                if (retryFailed || item.State != ItemState.Failed) (item.State, item.Failing, item.Retries) = (ItemState.Waiting, false, 0);
            if (items.Count == 0) return Task.CompletedTask;
            weightDone = sizeDone = 0;
            weightLeft = items.Where(i => i.State != ItemState.Failed).Sum(Weight);
            sizeLeft = items.Where(i => i.State != ItemState.Failed).Sum(i => i.Size);
            several = false;
            (speed, speedBytes, arrivedBytes) = (0, 0, 0);
            speedClock.Restart();
            Changed();
            mine = running = new CancellationTokenSource();
        }
        runClock.Restart();
        return Task.Run(() => Run(mine));
    }

    /// <summary>Stops where it is. Files on their way carry on from there next time.</summary>
    public void Pause() { lock (items) running?.Cancel(); }

    /// <summary>What everyone working on one run of the queue shares.</summary>
    sealed class Shift(CancellationTokenSource source)
    {
        public readonly CancellationToken Stop = source.Token;
        public readonly SemaphoreSlim Asking = new(1, 1); // one question on the screen at a time
        public WhenExists? RuleForAll;
        public int Moved, Skipped, Failed;
        /// <summary>The server cannot be reached any more, so there is no point in going on.</summary>
        public bool Halted;
        public void Cancel() => source.Cancel();
    }

    /// <summary>The connections to one server. Counts are only touched while holding the list.</summary>
    sealed class Crew(Site site)
    {
        public readonly Site Site = site;
        public readonly ConcurrentDictionary<string, SemaphoreSlim> Making = new();
        public readonly ConcurrentDictionary<string, bool> Made = new();
        public readonly SemaphoreSlim FirstLogin = new(1, 1);
        /// <summary>At work, of which logged in, of which busy logging in as an extra.</summary>
        public int Count, Connected, Joining;
        /// <summary>Working on something right now.</summary>
        public int Busy;
        /// <summary>Whether the server has shown it can take one file in parts. Null until known.</summary>
        public bool? SplitUploads, SplitDownloads;
        /// <summary>Connections the server turned down or kept dropping.</summary>
        public int Lost;
        public bool Borrowed, TurnedDown;
        public readonly SortedSet<int> FreeNumbers = [];
        public int Highest;
    }

    async Task Run(CancellationTokenSource mine)
    {
        var shift = new Shift(mine);
        try
        {
            while (true)
            {
                Site? site;
                lock (items) site = items.Find(i => i.State == ItemState.Waiting)?.Site;
                if (site == null) break;
                await RunSite(new Crew(site), shift);
                if (shift.Halted) return;
            }
            var parts = new List<string> { $"{shift.Moved} done" };
            if (shift.Skipped > 0) parts.Add($"{shift.Skipped} skipped");
            if (shift.Failed > 0) parts.Add($"{shift.Failed} failed and left in the queue");
            log("Queue finished: " + string.Join(", ", parts), shift.Failed > 0 ? LogKind.Problem : LogKind.Finished);
            Finished?.Invoke();
        }
        catch (OperationCanceledException) { log("Queue paused", LogKind.Command); }
        catch (Exception e) { log($"The queue has stopped: {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem); }
        finally
        {
            lock (items)
            {
                foreach (var item in items)
                {
                    if (item.State == ItemState.Working) item.State = ItemState.Waiting;
                    foreach (var part in item.Parts ?? []) if (part.State == PartState.Working) PartBack(item, part);
                }
                running = null;
                Changed();
            }
            runClock.Stop();
            mine.Dispose();
        }
    }

    /// <summary>Brings in as many connections as there is work for, and stays until all of them have finished.</summary>
    async Task RunSite(Crew crew, Shift shift)
    {
        var workers = new List<Task>();
        try
        {
            while (true)
            {
                Task news;
                lock (items)
                {
                    news = changed.Task;
                    var limit = crew.Borrowed ? 1 : Math.Max(1, threadsFor(crew.Site) - crew.Lost);
                    var waiting = shift.Halted ? 0 : Waiting(crew.Site, limit);
                    var unoccupied = crew.Count - crew.Busy;
                    // The first one goes ahead alone, to see whether the server can be reached at all.
                    var wanted = crew.Connected == 0 ? Math.Min(waiting, 1) - crew.Count : Math.Min(limit - crew.Count, waiting - unoccupied);
                    for (; wanted > 0; wanted--)
                    {
                        crew.Count++;
                        if (crew.FreeNumbers.Count == 0) crew.FreeNumbers.Add(++crew.Highest);
                        var number = crew.FreeNumbers.Min;
                        crew.FreeNumbers.Remove(number);
                        workers.Add(Task.Run(() => Work(crew, limit > 1 ? number : 0, number, shift)));
                    }
                    if (crew.Count == 0) break;
                }
                await news.WaitAsync(shift.Stop);
            }
        }
        finally { await Task.WhenAll(workers); } // every connection is finished with before the queue says so
    }

    /// <summary>One connection, taking one item after another.</summary>
    async Task Work(Crew crew, int label, int number, Shift shift)
    {
        ServerSession? link = null;
        bool borrowed = false, counted = false;
        var drops = 0;
        try
        {
            while (true)
            {
                var connected = link is { IsConnected: true };
                if (!connected) Uncount();
                Job? job;
                bool more;
                Task news;
                lock (items)
                {
                    news = changed.Task;
                    if (shift.Halted || !items.Exists(i => i.State != ItemState.Failed && i.Site.Id == crew.Site.Id)) return;
                    job = connected ? Take(crew.Site) : null;
                    more = Waiting(crew.Site, 1) > 0;
                    if (job != null) crew.Busy++;
                }
                if (!connected && more)
                {
                    (link, borrowed) = await Join(crew, label, shift);
                    if (link == null) return;
                    counted = true;
                    continue;
                }
                if (job is not (QueueItem item, var piece))
                {
                    await news.WaitAsync(shift.Stop); // others are still busy, and may hand something back
                    continue;
                }
                try
                {
                    var outcome = piece is Part part ? await DoPart(item, part, link!, shift) : await Process(item, link!, crew, shift);
                    if (outcome == Outcome.Moved) Interlocked.Increment(ref shift.Moved);
                    if (outcome == Outcome.Skipped) Interlocked.Increment(ref shift.Skipped);
                    if (outcome is Outcome.Moved or Outcome.Skipped) Finish(item, ItemState.Waiting);
                    if (outcome == Outcome.Moved) item.WhenDone?.Invoke(item.LocalPath);
                    drops = 0;
                }
                catch (ServerException e) when (e.Lost)
                {
                    Uncount();
                    bool others, giveUp;
                    lock (items)
                    {
                        others = crew.Connected > 0;
                        // A file that loses the connection every time is not tried for ever.
                        giveUp = ++drops > Math.Max(1, crew.Site.RetryCount) || e.Hopeless;
                        if (giveUp)
                        {
                            if (others) crew.Lost++;
                            else shift.Halted = true;
                        }
                        if (piece is Part part) PartBack(item, part);
                        else item.State = ItemState.Waiting;
                        Changed();
                    }
                    log($"{item.Name}: {e.Message}. " + (!giveUp ? "Connecting again" : others ? "Going on with one connection fewer" : "The queue has stopped"), LogKind.Problem);
                    if (giveUp) return;
                }
                catch (Exception e) when (e is ServerException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                    && piece is not Part && !Lasting(e) && item.Retries < (item.Upload ? Settings.RetryUploads : Settings.RetryDownloads) && !shift.Halted)
                {
                    // Something passing, such as the server cutting a file off. The file goes back in the queue to be tried again.
                    item.Retries++;
                    log($"{item.Name}: {e.Message.ReplaceLineEndings(" ")}. Trying again ({item.Retries} of {(item.Upload ? Settings.RetryUploads : Settings.RetryDownloads)})", LogKind.Problem);
                    lock (items) item.State = ItemState.Waiting;
                    drops = 0;
                }
                catch (Exception e) when (e is ServerException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    log($"{item.Name}: {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem);
                    item.Problem = e.Message.ReplaceLineEndings(" ");
                    if (piece is Part part) PartFailed(item, part, shift);
                    else
                    {
                        Interlocked.Increment(ref shift.Failed);
                        Finish(item, ItemState.Failed);
                    }
                    drops = 0;
                }
                finally
                {
                    lock (items)
                    {
                        crew.Busy--;
                        Changed();
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            shift.Cancel(); // nobody foresaw this one, so nothing carries on behind its back
            throw;
        }
        finally
        {
            Uncount();
            lock (items)
            {
                crew.Count--;
                crew.FreeNumbers.Add(number);
                Changed();
            }
            if (link != null && !borrowed) await link.Disconnect();
        }

        void Uncount()
        {
            if (!counted) return;
            counted = false;
            lock (items)
            {
                crew.Connected--;
                if (borrowed) crew.Borrowed = false;
            }
        }
    }

    /// <summary>
    /// Logs in. Null means this connection is not to be: the server allows no more of them, or cannot be reached at all.
    /// </summary>
    async Task<(ServerSession?, bool Borrowed)> Join(Crew crew, int label, Shift shift)
    {
        await crew.FirstLogin.WaitAsync(shift.Stop);
        var holding = true;
        try
        {
            bool extra;
            lock (items)
            {
                if (shift.Halted || crew.Borrowed) return default;
                extra = crew.Connected > 0;
                if (extra) crew.Joining++;
            }
            if (extra)
            {
                // Extra ones can log in side by side. One the server turns down is simply done without; one that
                // cannot reach it waits and tries again, as the first one does.
                crew.FirstLogin.Release();
                holding = false;
                for (var attempt = 1; ; attempt++)
                {
                    var fresh = makeSession(crew.Site, label);
                    try
                    {
                        await fresh.Connect(shift.Stop);
                        Settled(true);
                        return (fresh, false);
                    }
                    catch (ServerException e) when (!e.Answered && !e.Hopeless && attempt <= crew.Site.RetryCount && !shift.Halted)
                    {
                        fresh.Dispose();
                        await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, crew.Site.RetryDelay)), shift.Stop);
                    }
                    catch (Exception e)
                    {
                        fresh.Dispose();
                        Settled(false, turnedDown: e is ServerException { Answered: true });
                        if (e is ServerException) return default;
                        throw;
                    }
                }
            }
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var (link, borrowed) = await Open(crew.Site, label, shift.Stop);
                    lock (items)
                    {
                        crew.Connected++;
                        crew.Borrowed = borrowed;
                        Changed();
                    }
                    return (link, borrowed);
                }
                catch (ServerException e)
                {
                    // Waits the site's retry delay between tries, as many times as its retry count allows.
                    var (count, delay) = (crew.Site.RetryCount, Math.Max(1, crew.Site.RetryDelay));
                    var last = attempt > count || e.Hopeless;
                    log($"{e.Message}. {(last ? "The queue has stopped" : $"Trying again in {ServerException.Seconds(delay)} ({attempt} of {count})")}", LogKind.Problem);
                    if (!last)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(delay), shift.Stop);
                        continue;
                    }
                    lock (items) shift.Halted = true;
                    return default;
                }
            }
        }
        finally { if (holding) crew.FirstLogin.Release(); }

        void Settled(bool joined, bool turnedDown = false)
        {
            var say = 0;
            lock (items)
            {
                crew.Joining--;
                if (joined) crew.Connected++;
                else (crew.Lost, crew.TurnedDown) = (crew.Lost + 1, crew.TurnedDown || turnedDown);
                if (crew.Joining == 0 && crew.TurnedDown) (say, crew.TurnedDown) = (crew.Connected, false);
                Changed();
            }
            if (say > 0 && !shift.Stop.IsCancellationRequested) log($"The server does not allow more connections, so {say} {(say == 1 ? "is" : "are")} used", LogKind.Command);
        }
    }

    /// <summary>The next one that can go now. Only while holding the list.</summary>
    Job? Take(Site site)
    {
        // A part of a big file that is already on its way comes first.
        foreach (var split in items)
        {
            if (split.State != ItemState.Working || split.Site.Id != site.Id || split.Failing || split.Parts == null) continue;
            if (split.Parts.Find(p => p.State == PartState.Waiting) is not Part part) continue;
            part.State = PartState.Working;
            Changed();
            return new Job(split, part);
        }
        var busy = items.Where(i => i.State == ItemState.Working).ToList();
        // Never two at once on the same file, at either end. The second one waits for the first.
        var item = items.Find(i => i.State == ItemState.Waiting && i.Site.Id == site.Id && !busy.Exists(b =>
            b.LocalPath.Equals(i.LocalPath, StringComparison.OrdinalIgnoreCase) || b.RemotePath.Equals(i.RemotePath, StringComparison.OrdinalIgnoreCase)));
        if (item == null) return null;
        item.State = ItemState.Working;
        if (item.Parts == null)
        {
            item.Done = item.From = 0;
            item.Clock.Restart();
        }
        if (busy.Count > 0) several = true;
        Changed();
        return new Job(item, null);
    }

    void Finish(QueueItem item, ItemState state)
    {
        lock (items)
        {
            weightDone += Weight(item);
            weightLeft -= Weight(item);
            sizeDone += item.Size;
            sizeLeft -= item.Size;
            if (state == ItemState.Failed) item.State = state;
            else items.Remove(item);
            Changed();
        }
    }

    /// <summary>A login of its own, so folders can still be browsed meanwhile. Some servers allow only one, and then it is shared.</summary>
    async Task<(ServerSession, bool Borrowed)> Open(Site site, int label, CancellationToken stop)
    {
        var fresh = makeSession(site, label);
        try
        {
            await fresh.Connect(stop);
            return (fresh, false);
        }
        catch (ServerException e) when (e.Answered) // turned down, not out of reach
        {
            fresh.Dispose();
            if (findOpenSession(site) is not { IsConnected: true } open) throw;
            log($"A second login was not possible ({e.Message}), so the first one is shared", LogKind.Command);
            return (open, true);
        }
        catch (ServerException)
        {
            fresh.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs a transfer, and starts it again by way of a fresh login when no data has moved for the set number of seconds.
    /// </summary>
    async Task<T> Watched<T>(Func<long> progress, CancellationToken stop, Func<CancellationToken, Task<T>> move)
    {
        var limit = Settings.StallSeconds;
        if (limit <= 0) return await move(stop);
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var stalled = false;
        var watcher = Task.Run(async () =>
        {
            var (last, since) = (progress(), DateTime.UtcNow);
            while (true)
            {
                try { await Task.Delay(1000, watch.Token); }
                catch (OperationCanceledException) { return; }
                var now = progress();
                if (now != last) (last, since) = (now, DateTime.UtcNow);
                else if (DateTime.UtcNow - since >= TimeSpan.FromSeconds(limit))
                {
                    stalled = true;
                    watch.Cancel();
                    return;
                }
            }
        });
        try { return await move(watch.Token); }
        catch (OperationCanceledException) when (stalled && !stop.IsCancellationRequested)
        {
            throw new ServerException($"No data for {ServerException.Seconds(limit)}", lost: true);
        }
        finally
        {
            watch.Cancel();
            await watcher;
        }
    }

    /// <summary>Stops a download that would fill the disk. Space taken by a file it replaces is counted as free.</summary>
    static void CheckRoom(string localPath, long needed)
    {
        if (needed <= 0) return;
        // The disk the file goes on: the one whose start is the longest match, which also covers drives mounted in a folder.
        var full = Path.GetFullPath(localPath);
        var drive = DriveInfo.GetDrives().Where(d => d.IsReady && full.StartsWith(d.RootDirectory.FullName, StringComparison.OrdinalIgnoreCase))
            .MaxBy(d => d.RootDirectory.FullName.Length);
        if (drive == null) return; // a network folder, say, where Windows cannot tell
        long free;
        try { free = drive.AvailableFreeSpace; }
        catch (IOException) { return; }
        if (free < needed) throw new NoRoomException($"Not enough free space on {drive.Name.TrimEnd('\\')}: {Display.Size(needed)} needed, {Display.Size(free)} free");
    }

    /// <summary>A no from the server, or a missing or locked file here, would only happen again.</summary>
    static bool Lasting(Exception e) => e is ServerException { Lasting: true } or NoRoomException or FileNotFoundException or DirectoryNotFoundException
        or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    // ---- one item ----

    async Task<Outcome> Process(QueueItem item, ServerSession link, Crew crew, Shift shift)
    {
        var stop = shift.Stop;
        if (item.IsFolder)
        {
            await EnsureFolder(item, item.Upload ? item.RemotePath : item.LocalPath, link, crew, stop);
            return Outcome.Moved;
        }
        await EnsureFolder(item, item.Upload ? ServerPath.Split(item.RemotePath).Folder : Path.GetDirectoryName(item.LocalPath)!, link, crew, stop);
        if (item.Parts != null && await CarryOnSplit(item, link, shift) is Outcome carriedOn) return carriedOn;

        long size;
        DateTime? date;
        long? there;
        if (item.Upload)
        {
            var file = new FileInfo(item.LocalPath);
            if (!file.Exists) throw new FileNotFoundException("The file is no longer there");
            (size, date) = (file.Length, file.LastWriteTimeUtc);
            there = await link.SizeOf(item.RemotePath, stop);
        }
        else
        {
            size = await link.SizeOf(item.RemotePath, stop) ?? throw new FileNotFoundException("The file is no longer on the server");
            date = await link.DateOf(item.RemotePath, stop);
            var file = new FileInfo(item.LocalPath);
            there = file.Exists ? file.Length : null;
        }
        Resize(item, size);

        long start = 0;
        if (there is long target)
        {
            // Ours, from before. After a power cut the last few megabytes fetched may never have been written, so they come again.
            if (item.Started && target <= size) start = item.Restored && !item.Upload ? Math.Max(0, target - RefetchAfterRestore) : target;
            else
            {
                var choice = Rule();
                if (choice == WhenExists.Ask)
                {
                    var targetDate = item.Upload ? await link.DateOf(item.RemotePath, stop) : File.GetLastWriteTimeUtc(item.LocalPath);
                    await shift.Asking.WaitAsync(stop);
                    try
                    {
                        choice = Rule(); // an answer for all of them may have been given meanwhile
                        if (choice == WhenExists.Ask) choice = Ask(new ExistsQuestion(item.Name, item.Upload, size, date, target, targetDate));
                    }
                    finally { shift.Asking.Release(); }
                }
                if (choice == WhenExists.Skip || (choice == WhenExists.Resume && target == size))
                {
                    if (target == size) log($"Skipped: {item.Name} is already there", LogKind.Command);
                    else log($"Skipped: {item.Name}. The sizes differ: {Display.Size(size)} here to copy, {Display.Size(target)} already there", LogKind.Problem);
                    return Outcome.Skipped;
                }
                if (choice == WhenExists.Resume) start = target;
            }

            WhenExists Rule()
            {
                if (item.Replace) return WhenExists.Overwrite;
                var rule = shift.RuleForAll ?? item.Site.WhenExists;
                return rule == WhenExists.Resume && target > size ? WhenExists.Ask : rule; // nothing to carry on from
            }
        }

        WhenExists Ask(ExistsQuestion question)
        {
            bool alone;
            lock (items) alone = items.Count(i => i.State == ItemState.Working) == 1;
            item.Clock.Stop();
            if (alone) runClock.Stop();
            var answer = ask(question);
            item.Clock.Start();
            runClock.Start();
            if (answer.Choice is not WhenExists chosen)
            {
                shift.Cancel();
                throw new OperationCanceledException();
            }
            if (answer.ForAll) shift.RuleForAll = chosen;
            return chosen;
        }

        if (!item.Upload && Settings.CheckFreeSpace) CheckRoom(item.LocalPath, size - start - (there is long had && start == 0 ? had : 0));
        var wholeAlready = item.Started && there == size;
        if (start == 0 && !wholeAlready && await StartSplit(item, size, date, link, crew, shift)) return Outcome.Split;
        Begin(start);
        if (!wholeAlready)
        {
            item.Started = true;
            long done;
            try { done = await Move(start); }
            catch (ServerException e) when (!e.Lost && start > 0 && item.Done == start)
            {
                log("This server does not allow carrying on part way, so the whole file is sent again", LogKind.Command);
                Begin(start = 0);
                done = await Move(0);
            }

            async Task<(long, long?)> Measure() => (item.Upload ? done : size,
                item.Upload ? await link.SizeOf(item.RemotePath, stop) : new FileInfo(item.LocalPath).Length);

            Task<long> Move(long from) => Watched(() => item.Done, stop, token => item.Upload
                ? link.Upload(item.LocalPath, item.RemotePath, from, Report, token)
                : link.Download(item.RemotePath, item.LocalPath, from, Report, token));

            void Report(long now)
            {
                Interlocked.Add(ref arrivedBytes, now - item.Done);
                item.Done = now;
            }

            // The same file must now be at both ends.
            var (expected, arrived) = await Measure();
            if (arrived != expected && start > 0)
            {
                log($"{item.Name} does not add up after carrying on, so the whole file is sent again", LogKind.Command);
                Begin(start = 0);
                done = await Move(0);
                (expected, arrived) = await Measure();
            }
            if (arrived != expected)
            {
                item.Started = false; // something is off, so next time it asks instead of carrying on
                throw new IOException($"The size is wrong after the transfer: {expected} bytes expected, {arrived ?? 0} arrived");
            }
        }
        var time = item.Clock.Elapsed;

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
        return Outcome.Moved;

        void Begin(long from)
        {
            lock (items)
            {
                item.Done = item.From = from;
                item.Clock.Restart();
            }
        }
    }

    async Task EnsureFolder(QueueItem item, string folder, ServerSession link, Crew crew, CancellationToken stop)
    {
        if (folder == item.BaseFolder || crew.Made.ContainsKey(folder)) return;
        var gate = crew.Making.GetOrAdd(folder, _ => new SemaphoreSlim(1, 1)); // several files may need it at the same moment
        await gate.WaitAsync(stop);
        try
        {
            if (crew.Made.ContainsKey(folder)) return;
            if (item.Upload) await link.MakeFolder(folder, stop);
            else Directory.CreateDirectory(folder);
            crew.Made[folder] = true;
        }
        finally { gate.Release(); }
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
            sizeLeft += size - item.Size;
            item.Size = size;
        }
    }

    long arrivedBytes, speedBytes;
    double speed;
    readonly Stopwatch speedClock = new();

    /// <summary>Everything going across together, smoothed over the last few moments. Only while holding the list.</summary>
    double Speed()
    {
        var seconds = speedClock.Elapsed.TotalSeconds;
        if (seconds >= 0.5)
        {
            var bytes = Interlocked.Read(ref arrivedBytes);
            var now = Math.Max(0, bytes - speedBytes) / seconds;
            speed = speed == 0 ? now : speed * 0.7 + now * 0.3;
            speedBytes = bytes;
            speedClock.Restart();
        }
        return speed;
    }

    public Progress Snapshot()
    {
        lock (items)
        {
            if (running == null) return default;
            var busy = items.Where(i => i.State == ItemState.Working).ToList();
            if (busy.Count == 0 && !several) return default;
            var rate = Speed();
            long here = busy.Sum(i => Math.Min(i.Done, i.Size)), begun = busy.Sum(i => i.From);

            double through = weightDone + (here - begun), left = Math.Max(0, weightLeft - here), time = runClock.Elapsed.TotalSeconds;
            TimeSpan? queue = through > PerFile && time > 1 ? TimeSpan.FromSeconds(Math.Min(time * left / through, 3.6e6)) : null;

            if (several)
            {
                var doing = busy.Count switch
                {
                    0 => "",
                    1 => Doing(busy[0]),
                    _ => $"{(busy.TrueForAll(i => i.Upload) ? "Sending" : busy.TrueForAll(i => !i.Upload) ? "Fetching" : "Transferring")} {busy.Count} at once",
                };
                return new Progress(true, doing, sizeDone + here, sizeDone + sizeLeft, rate, runClock.Elapsed, queue, queue);
            }

            var item = busy[0];
            var elapsed = item.Clock.Elapsed;
            if (rate < 1 && elapsed.TotalSeconds > 0.2) rate = (here - begun) / elapsed.TotalSeconds;
            TimeSpan? remaining = rate > 1 ? TimeSpan.FromSeconds((item.Size - here) / rate) : null;
            if (remaining is TimeSpan r && (weightLeft <= Weight(item) || queue == null || queue < r)) queue = r;
            return new Progress(true, Doing(item), here, item.Size, rate, elapsed, remaining, queue);
        }

        static string Doing(QueueItem item) => item.IsFolder ? $"Making folder {item.Name}" :
            $"{(item.Upload ? "Sending" : "Fetching")} {item.Name}{(item.Parts is { Count: var parts } ? $" in {parts} parts" : "")}";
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
            if (SkipList.Skips(Path.GetFileName(path))) { log($"Skipped {path} (on the skip list)", LogKind.Command); return; }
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
            if (SkipList.Skips(entry.Name)) { log($"Skipped {entry.FullPath} (on the skip list)", LogKind.Command); return; }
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

/// <summary>The PC's disk has no room for a download. Trying again would not help.</summary>
sealed class NoRoomException(string message) : IOException(message);
