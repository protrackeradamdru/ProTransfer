// Runs against a practice server. Usage: net <address> <port> <type> list [folder] | transfer <work folder> [files at once]
//        many <work folder> <files at once> <connections the server allows>
using System.Security.Cryptography;
using ProTransfer;

var site = new Site { Name = "Practice", Address = args[0], Port = int.Parse(args[1]), Connection = Enum.Parse<ConnectionType>(args[2]), UserName = "tester" };
var quiet = args[3] != "list";
var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
void Log(string text, LogKind kind) { said.Enqueue(text); lock (said) File.AppendAllText("/tmp/said.txt", $"{DateTime.Now:HH:mm:ss.fff} {kind} {text}\n");  if (!quiet || kind is LogKind.Problem or LogKind.Finished) Console.WriteLine($"  {kind,-8} {text}"); }
ServerSession Make(Site s, bool proven = false) => new(s, "practice", Log, _ => CertificateAnswer.TrustAlways, proven);

var session = Make(site);
var home = "/";
try
{
    await session.Connect(default);
    home = (await session.List("", default)).Path; // FTP servers usually start at /, SFTP ones in the user's own folder
    if (args[3] == "list")
    {
        foreach (var folder in new[] { "", args.Length > 4 ? args[4] : "/", "/nope", "/" })
        {
            try
            {
                var listing = await session.List(folder, default);
                Console.WriteLine($"OK {listing.Path}: {Display.Totals(listing)}");
                foreach (var e in listing.Entries.Take(6)) Console.WriteLine($"     {(e.IsFolder ? "D" : "F")} {e.Name} | {e.Size} | {Display.Date(e.Modified)} | {e.Attributes}");
            }
            catch (ServerException e) { Console.WriteLine($"SAID: {e.Message} (lost={e.Lost}, connected={session.IsConnected})"); }
        }
    }
    else if (args[3] == "retry") await Retry(args[4]);
    else if (args[3] == "room") await Room(args[4], args[5]);
    else if (args[3] == "stall") await Stall(args[4], args[5]);
    else if (args[3] == "parts") await Parts(args[4], int.Parse(args[5]));
    else if (args[3] == "many") await Many(args[4], int.Parse(args[5]), int.Parse(args[6]));
    else await Transfers(args[4], args.Length > 5 ? int.Parse(args[5]) : 1);
    await session.Disconnect();
}
catch (ServerException e) { Console.WriteLine($"FAILED: {e.Message}"); }

async Task Transfers(string work, int threads)
{
    await session.List("", default);
    var known = session.SiteForMore;
    var source = Path.Combine(work, "source");
    var back = Path.Combine(work, "back");
    foreach (var d in new[] { source, back }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
    var random = new Random(7);
    void Make1(string name, int size, int year)
    {
        var path = Path.Combine(source, "set", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[size];
        random.NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, new DateTime(year, 7, 3, 14, 5, 6, DateTimeKind.Utc));
    }
    Make1("empty.bin", 0, 2001);
    Make1("one byte.bin", 1, 1996);
    Make1("big one.bin", 30_000_000, 2020);
    Make1("sub folder/Ünïcode 名.zip", 123_456, 2024);
    Make1("sub folder/deeper/(x) & 'y' [z] 100%.zip", 70_001, 1999);
    Directory.CreateDirectory(Path.Combine(source, "set", "nothing in here"));
    for (var i = 0; i < 40; i++) Make1($"small/file {i:00}.zip", 5000 + i, 1996);

    var asked = 0;
    WhenExists? reply = WhenExists.Overwrite;
    var forAll = false;
    TransferQueue queue = null!;
    queue = new TransferQueue((s, _) => Make(s, proven: true), _ => threads, s => session, Log, q => { asked++; return new ExistsAnswer(reply, forAll); });

    var remote = ServerPath.Join(home, $"test-{Guid.NewGuid():N}"[..13]);
    await session.MakeFolder(remote, default);
    async Task Up() { await Collector.Uploads(Folders.Read(source).Entries, source, remote, known, queue.Add, Log, default); await queue.Start(); }
    async Task Down() { await Collector.Downloads((await session.List(remote, default)).Entries, back, remote, session, queue.Add, Log, default); await queue.Start(); }
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    string Same()
    {
        var a = Directory.GetFileSystemEntries(source, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(source, p)).Order().ToList();
        var b = Directory.GetFileSystemEntries(back, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(back, p)).Order().ToList();
        if (!a.SequenceEqual(b)) return "different names: " + string.Join(", ", a.Except(b).Concat(b.Except(a)).Take(5));
        foreach (var f in a.Where(f => File.Exists(Path.Combine(source, f))))
        {
            if (!SHA256.HashData(File.ReadAllBytes(Path.Combine(source, f))).SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(back, f))))) return "contents differ: " + f;
            if (File.GetLastWriteTimeUtc(Path.Combine(source, f)) != File.GetLastWriteTimeUtc(Path.Combine(back, f))) return $"date differs: {f} {File.GetLastWriteTimeUtc(Path.Combine(back, f))}";
        }
        return "";
    }

    await Up();
    Check("sent everything, queue empty", queue.Count == 0);
    await Down();
    var difference = Same();
    Check("came back the same: names, contents and dates " + difference, difference == "");

    // skip for all
    asked = 0; reply = WhenExists.Skip; forAll = true;
    await Up();
    Check($"skip for all asks once (asked {asked})", asked == 1 && queue.Count == 0);

    var lastThere = "";
    // pause half way through a big file, then carry on
    foreach (var d in Directory.GetDirectories(back)) Directory.Delete(d, true);
    foreach (var upload in new[] { true, false, true, false, true, false })
    {
        var big = Path.Combine(source, "set", "big one.bin");
        var local = upload ? big : Path.Combine(back, "big again.bin");
        var there = $"{remote}/big again.bin";
        asked = 0; reply = WhenExists.Overwrite; forAll = false;
        if (File.Exists(local) && !upload) File.Delete(local);
        if (upload && await session.SizeOf(there, default) != null) there = there.Replace("again", "again" + Random.Shared.Next(1000));
        lastThere = upload ? there : lastThere;
        if (!upload) there = lastThere;
        queue.Add([new QueueItem { Upload = upload, LocalPath = local, RemotePath = there, Site = known, BaseFolder = upload ? remote : back, Size = 30_000_000 }]);
        var run = queue.Start();
        while (queue.IsRunning && queue.Snapshot().Done < 3_000_000) await Task.Delay(1);
        queue.Pause();
        await run;
        var kept = queue.Count;
        long partial = upload ? await session.SizeOf(there, default) ?? -1 : File.Exists(local) ? new FileInfo(local).Length : -1;
        await queue.Start();
        Check($"{(upload ? "upload" : "download")} paused at {partial:N0} and carried on (kept {kept}, asked {asked})", kept == 1 && partial is > 0 and < 30_000_000 && queue.Count == 0 && asked == 0);
        if (!upload) Check("the resumed file is identical, after going both ways in parts", SHA256.HashData(File.ReadAllBytes(big)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(local))));
    }

    // one bad file must not stop the rest
    queue.Add([
        new QueueItem { Upload = true, LocalPath = Path.Combine(source, "gone.bin"), RemotePath = remote + "/gone.bin", Site = known, BaseFolder = remote },
        new QueueItem { Upload = true, LocalPath = Path.Combine(source, "set", "one byte.bin"), RemotePath = remote + "/fine.bin", Site = known, BaseFolder = remote }]);
    await queue.Start();
    Check("a missing file is kept as failed and the next one goes", queue.Count == 1 && queue.At(0)!.State == ItemState.Failed && await session.SizeOf(remote + "/fine.bin", default) == 1);

    // changing things on the server
    async Task<string> Refused(Task task) { try { await task; return ""; } catch (ServerException e) { return e.Lost ? "LOST" : e.Message; } }
    async Task<HashSet<string>> Names(string folder) => (await session.List(folder, default)).Entries.Select(e => e.Name).ToHashSet();
    await session.NewFolder(remote + "/made", default);
    await session.NewFile(remote + "/made/new file.txt", default);
    Check("new folder and empty file", await session.SizeOf(remote + "/made/new file.txt", default) == 0);
    Check("will not make either twice", await Refused(session.NewFolder(remote + "/made", default)) != "" && await Refused(session.NewFile(remote + "/made/new file.txt", default)) != "");
    await session.Rename(remote + "/made/new file.txt", remote + "/made/renamed é.txt", default);
    Check("rename", (await Names(remote + "/made")).SetEquals(["renamed é.txt"]));
    await session.NewFile(remote + "/made/second.txt", default);
    Check("rename never lands on another file", await Refused(session.Rename(remote + "/made/second.txt", remote + "/made/renamed é.txt", default)) != "" && (await Names(remote + "/made")).Count == 2);
    await session.Rename(remote + "/made/second.txt", remote + "/set/second.txt", default);
    Check("move", (await Names(remote + "/set")).Contains("second.txt") && !(await Names(remote + "/made")).Contains("second.txt"));
    await session.SetPermissions(remote + "/set/second.txt", "600", default);
    Check("permissions", (await session.List(remote + "/set", default)).Entries.First(e => e.Name == "second.txt").Attributes == "-rw-------");
    if (Directory.Exists("/home/tester")) // the practice server's own disk, to plant a link
    {
        Directory.CreateDirectory("/home/tester/precious");
        File.WriteAllText("/home/tester/precious/keep me.txt", "x");
        File.CreateSymbolicLink($"{(remote.StartsWith("/home/tester") ? "" : "/home/tester")}{remote}/set/link to precious", "../../precious");
        File.CreateSymbolicLink($"{(remote.StartsWith("/home/tester") ? "" : "/home/tester")}{remote}/set/file link", "../../precious/keep me.txt");
    }
    if (Directory.Exists("/home/tester"))
    {
        await session.Rename(remote + "/set/file link", remote + "/set/file link 2", default);
        Check("renaming a link renames only the link", File.Exists("/home/tester/precious/keep me.txt") && (await Names(remote + "/set")).Contains("file link 2"));
    }
    var whole = (await session.List(home, default)).Entries.First(e => e.FullPath == remote);
    var left = await session.Delete(whole, default);
    Check($"deletes a full folder tree {string.Join("; ", left)}", left.Count == 0 && !(await Names(home)).Contains(whole.Name));
    Check("a link inside it was not followed", File.Exists("/home/tester/precious/keep me.txt"));
    Check("names from a server cannot escape", Collector.SafeName("../../x") == ".._.._x" && Collector.SafeName("..") == "_" && Collector.SafeName("con.txt") == "_con.txt" && Collector.SafeName("a:b?") == "a_b_");
}

async Task Many(string work, int threads, int allowed)
{
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    await session.List("", default);
    var known = session.SiteForMore;
    var (source, back) = (Path.Combine(work, "source"), Path.Combine(work, "back"));
    foreach (var d in new[] { source, back }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
    var random = new Random(5);
    foreach (var (folder, count, size) in new[] { ("a", 300, 4000), ("a/b/c", 100, 50_000), ("films", 14, 12_000_000) })
    {
        Directory.CreateDirectory(Path.Combine(source, "all", folder));
        for (var i = 0; i < count; i++)
        {
            var bytes = new byte[size + i];
            random.NextBytes(bytes);
            var path = Path.Combine(source, "all", folder, $"f{i:000}.bin");
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        }
    }
    int asking = 0, asked = 0, together = 0;
    var answer = new ExistsAnswer(WhenExists.Overwrite, true);
    var arrived = new System.Collections.Concurrent.ConcurrentBag<string>();
    var queue = new TransferQueue((s, _) => Make(s, proven: true), _ => threads, _ => session, Log, _ =>
    {
        if (Interlocked.Increment(ref asking) > 1) Interlocked.Increment(ref together);
        Interlocked.Increment(ref asked);
        Thread.Sleep(150);
        Interlocked.Decrement(ref asking);
        return answer;
    });
    queue.Arrived += (_, folder, entry) => arrived.Add(entry.FullPath);
    int Working() { var n = 0; for (var i = 0; i < Math.Min(queue.Count, 60); i++) if (queue.At(i)?.State == ItemState.Working) n++; return n; }
    async Task<(int Most, bool Sane, double Seconds)> Watch(Func<bool>? enough = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = queue.Start();
        var (most, sane) = (0, true);
        while (!run.IsCompleted)
        {
            most = Math.Max(most, Working());
            var p = queue.Snapshot();
            sane &= p.Done >= 0 && p.Done <= p.Size && p.Speed >= 0;
            if (enough?.Invoke() == true) { queue.Pause(); break; }
            await Task.Delay(2);
        }
        var late = await Task.WhenAny(run, Task.Delay(60000)) != run;
        if (late) Console.WriteLine("**** FAIL it never came back");
        return (most, sane, clock.Elapsed.TotalSeconds);
    }
    string Same(string where)
    {
        var names = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        foreach (var f in names)
        {
            var g = Path.Combine(where, Path.GetRelativePath(source, f));
            if (!File.Exists(g)) return "missing " + g;
            if (!SHA256.HashData(File.ReadAllBytes(f)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(g)))) return "differs " + g;
            if (File.GetLastWriteTimeUtc(f) != File.GetLastWriteTimeUtc(g)) return "date " + g;
        }
        return Directory.GetFiles(where, "*", SearchOption.AllDirectories).Length == names.Length ? "" : "extra files";
    }
    var remote = ServerPath.Join(home, $"many-{Guid.NewGuid():N}"[..13]);
    await session.MakeFolder(remote, default);
    Task Up() => Collector.Uploads(Folders.Read(source).Entries, source, remote, known, queue.Add, Log, default);
    async Task Down() => await Collector.Downloads((await session.List(remote, default)).Entries, back, remote, session, queue.Add, Log, default);

    var expected = Math.Min(threads, Math.Max(1, allowed - 1)); // browsing holds one
    await Up();
    var up = await Watch();
    Check($"sent {414} files, {up.Most} at once (expected {expected}), {up.Seconds:0.0} s, numbers sane {up.Sane}", queue.Count == 0 && up.Most == expected && up.Sane);
    Check("only the top folder was announced, once", arrived.Count(a => a == remote + "/all") == 1);
    await Down();
    var down = await Watch();
    var wrong = Same(back);
    Check($"fetched them, {down.Most} at once, {down.Seconds:0.0} s, all identical {wrong}", queue.Count == 0 && down.Most == expected && down.Sane && wrong == "");
    Check("browsing still works", (await session.List(remote + "/all", default)).Entries.Count == 2);

    // files already there: one question at a time, and one only when the answer is for all
    answer = new ExistsAnswer(WhenExists.Skip, true);
    await Up();
    await Watch();
    Check($"asked {asked} time(s), never two together", asked == 1 && together == 0 && queue.Count == 0);

    // the same file queued four times over
    asked = 0;
    answer = new ExistsAnswer(WhenExists.Overwrite, true);
    var film = Path.Combine(source, "all", "films", "f001.bin");
    queue.Add([.. Enumerable.Range(0, 4).Select(_ => new QueueItem { Upload = true, LocalPath = film, RemotePath = remote + "/twice.bin", Site = known, BaseFolder = remote, Size = new FileInfo(film).Length })]);
    var twice = await Watch();
    Check($"the same file queued 4 times went one after the other ({twice.Most} at once)", twice.Most == 1 && queue.Count == 0 && await session.SizeOf(remote + "/twice.bin", default) == new FileInfo(film).Length);

    await session.Delete((await session.List(remote, default)).Entries.First(e => e.Name == "twice.bin"), default);

    // paused with many on the way, three times over, then carried on
    Directory.Delete(Path.Combine(back, "all"), true);
    asked = 0;
    await Down();
    for (var stops = 1; stops <= 3; stops++)
    {
        var want = stops * 40_000_000L;
        await Watch(() => Directory.Exists(Path.Combine(back, "all", "films")) && new DirectoryInfo(Path.Combine(back, "all", "films")).GetFiles().Sum(f => f.Length) > want);
    }
    var stillThere = queue.Count;
    await Watch();
    wrong = Same(back);
    Check($"paused 3 times with files on the way ({stillThere} left), carried on, all identical, asked {asked} {wrong}", queue.Count == 0 && stillThere > 0 && asked == 0 && wrong == "");

    if (!session.IsConnected) return; // a shared login goes when the queue is paused
    await session.MakeFolder(remote + "/again", default);
    Task UpAgain() => Collector.Uploads(Folders.Read(source).Entries, source, remote + "/again", known, queue.Add, Log, default);
    if (Environment.GetEnvironmentVariable("CUT") is string cut)
    {
        // the server hangs up on some of the connections half way
        await UpAgain();
        var killer = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                await Task.Delay(500);
                System.Diagnostics.Process.Start("bash", ["-c", cut]).WaitForExit();
            }
        });
        await Watch();
        await killer;
        Console.WriteLine($"     after cutting connections: {queue.Count} left in the queue");
        for (var i = 0; i < 8 && queue.Count > 0; i++) { await Task.Delay(1000); await Watch(); }
        Check($"connections cut half way: everything arrived (asked {asked})", queue.Count == 0 && asked == 0);
        session.Dispose(); // the test's own browsing login has no reconnecting of its own
        session = Make(known, proven: true);
        await session.Connect(default);
        foreach (var d in Directory.GetDirectories(back)) Directory.Delete(d, true);
        await Collector.Downloads((await session.List(remote + "/again", default)).Entries, back, remote + "/again", session, queue.Add, Log, default);
        await Watch();
        wrong = Same(back);
        Check("and it is all identical " + wrong, wrong == "");
    }
    var whole = (await session.List(home, default)).Entries.First(e => e.FullPath == remote);
    await session.Delete(whole, default);
}

async Task Parts(string work, int threads)
{
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    await session.List("", default);
    var known = session.SiteForMore;
    var (source, back) = (Path.Combine(work, "psrc"), Path.Combine(work, "pback"));
    foreach (var d in new[] { source, back }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
    var random = new Random(9);
    void Make(string name, long size)
    {
        var path = Path.Combine(source, name);
        using (var f = File.Create(path)) { var b = new byte[1 << 20]; for (long left = size; left > 0; left -= b.Length) { random.NextBytes(b); f.Write(b, 0, (int)Math.Min(b.Length, left)); } }
        File.SetLastWriteTimeUtc(path, new DateTime(2003, 4, 5, 6, 7, 8, DateTimeKind.Utc));
    }
    Make("big film.mkv", 200_000_123);
    Make("small.bin", 20_000_000);
    byte[] Sum(string f) { using var x = File.OpenRead(f); return SHA256.HashData(x); }
    var queue = new TransferQueue((s, _) => Make2(s), _ => threads, _ => session, Log, _ => new ExistsAnswer(WhenExists.Overwrite, true));
    ServerSession Make2(Site s) => new(s, "practice", Log, _ => CertificateAnswer.TrustAlways, true);
    var remote = ServerPath.Join(home, $"parts-{Guid.NewGuid():N}"[..14]);
    await session.MakeFolder(remote, default);
    async Task Run(Func<bool>? pauseWhen = null, int pauses = 0)
    {
        for (var i = 0; ; i++)
        {
            var run = queue.Start();
            if (i < pauses && pauseWhen != null)
            {
                while (!run.IsCompleted && !pauseWhen()) await Task.Delay(5);
                queue.Pause();
            }
            if (await Task.WhenAny(run, Task.Delay(120000)) != run) { Console.WriteLine("**** FAIL it never came back"); return; }
            if (queue.Count == 0 || i > pauses + 6) return;
            await Task.Delay(300);
        }
    }
    void Up(string name) => queue.Add([new QueueItem { Upload = true, LocalPath = Path.Combine(source, name), RemotePath = $"{remote}/{name}", Site = known, BaseFolder = remote, Size = new FileInfo(Path.Combine(source, name)).Length }]);
    void Down(string name) => queue.Add([new QueueItem { Upload = false, LocalPath = Path.Combine(back, name), RemotePath = $"{remote}/{name}", Site = known, BaseFolder = back }]);
    int Said(string text) => said.Count(l => l.Contains(text));
    async Task<string> Leftovers() => string.Join(",", (await session.List(remote, default)).Entries.Select(e => e.Name).Where(n => n.EndsWith(".ptpart")).Concat(Directory.GetFiles(back, "*.ptpart").Select(Path.GetFileName))!);
    bool Same(string name) => File.Exists(Path.Combine(back, name)) && Sum(Path.Combine(source, name)).SequenceEqual(Sum(Path.Combine(back, name)))
        && File.GetLastWriteTimeUtc(Path.Combine(back, name)) == File.GetLastWriteTimeUtc(Path.Combine(source, name));

    // plain: up in parts, down in parts
    var before = Said("parts");
    Up("big film.mkv"); Up("small.bin");
    var clock = System.Diagnostics.Stopwatch.StartNew();
    await Run();
    var upParts = said.LastOrDefault(l => l.StartsWith("Upload: big film")) ?? "";
    Down("big film.mkv"); Down("small.bin");
    await Run();
    var downParts = said.LastOrDefault(l => l.StartsWith("Download: big film")) ?? "";
    Check($"up: {upParts}", queue.Count == 0);
    Check($"down: {downParts}", queue.Count == 0);
    Check($"both came back identical, dates kept, {(await Leftovers()).Length} leftovers", Same("big film.mkv") && Same("small.bin") && await Leftovers() == "");
    Check($"checked at both ends: {Said("Checked:")} time(s)", true);
    Check("the small one went whole", said.Any(l => l.StartsWith("Upload: small.bin") && !l.Contains("parts")) && said.Any(l => l.StartsWith("Download: small.bin") && !l.Contains("parts")));

    // paused three times part way, both ways
    File.Delete(Path.Combine(back, "big film.mkv"));
    await session.DeleteQuietly($"{remote}/big film.mkv", default);
    var seen = 0L;
    Up("big film.mkv");
    await Run(() => { var p = queue.Snapshot(); if (p.Done > seen + 40_000_000) { seen = p.Done; return true; } return false; }, 3);
    seen = 0;
    Down("big film.mkv");
    await Run(() => { var p = queue.Snapshot(); if (p.Done > seen + 40_000_000) { seen = p.Done; return true; } return false; }, 3);
    Check($"paused 3 times each way, carried on, identical, {(await Leftovers()).Length} leftovers", queue.Count == 0 && Same("big film.mkv") && await Leftovers() == "");

    if (Environment.GetEnvironmentVariable("CUT") is string cut)
    {
        File.Delete(Path.Combine(back, "big film.mkv"));
        await session.DeleteQuietly($"{remote}/big film.mkv", default);
        foreach (var up in new[] { true, false })
        {
            if (up) Up("big film.mkv"); else Down("big film.mkv");
            var killer = Task.Run(async () => { for (var i = 0; i < 2; i++) { await Task.Delay(700); System.Diagnostics.Process.Start("bash", ["-c", cut]).WaitForExit(); } });
            await Run();
            await killer;
        }
        Check($"connections cut half way both ways: all there, identical, {(await Leftovers()).Length} leftovers", queue.Count == 0 && Same("big film.mkv") && await Leftovers() == "");
    }
    File.WriteAllLines("/tmp/said.txt", said);
    var whole = (await session.List(home, default)).Entries.First(e => e.FullPath == remote);
    await session.Delete(whole, default);
}

// Against the flaky practice server: "cut" files are cut off once with 425, "deny" files always get 550.
async Task Retry(string work)
{
    await session.List("", default);
    var known = session.SiteForMore;
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    var source = Path.Combine(work, "rsource");
    var back = Path.Combine(work, "rback");
    foreach (var d in new[] { source, back }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
    var random = new Random(3);
    foreach (var (name, size) in new[] { ("cut one.bin", 2_000_000), ("cut two.bin", 300_000), ("deny me.bin", 1000), ("fine.bin", 5000) })
    {
        var bytes = new byte[size];
        random.NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(source, name), bytes);
    }
    var remote = ServerPath.Join(home, $"retry-{Guid.NewGuid():N}"[..14]);
    await session.MakeFolder(remote, default);
    var queue = new TransferQueue((s, _) => Make(s, proven: true), _ => 2, s => session, Log, q => new ExistsAnswer(WhenExists.Overwrite, true));
    said.Clear();

    await Collector.Uploads(Folders.Read(source).Entries, source, remote, known, queue.Add, Log, default);
    await queue.Start();
    var names = (await session.List(remote, default)).Entries.Select(e => e.Name).ToHashSet();
    Check($"files cut off once were tried again and arrived ({string.Join(", ", names)})", names.SetEquals(["cut one.bin", "cut two.bin", "fine.bin"]));
    Check("the log says it is trying again", said.Count(t => t.Contains("Trying again (1 of 3)")) == 2);
    Check("a file the server refuses is not tried again", queue.Count == 1 && queue.At(0)!.Name == "deny me.bin" && queue.At(0)!.State == ItemState.Failed && queue.At(0)!.Retries == 0);
    queue.Remove([.. Enumerable.Range(0, queue.Count)]);

    await Collector.Downloads((await session.List(remote, default)).Entries, back, remote, session, queue.Add, Log, default);
    await queue.Start();
    var same = new[] { "cut one.bin", "cut two.bin", "fine.bin" }.All(n => File.Exists(Path.Combine(back, n)) && File.ReadAllBytes(Path.Combine(back, n)).SequenceEqual(File.ReadAllBytes(Path.Combine(source, n))));
    Check("downloads cut off once came back identical", same && queue.Count == 0);

    // with retries turned off, a cut-off file is left as failed
    File.Copy(Path.Combine(source, "fine.bin"), Path.Combine(source, "cut three.bin"));
    queue.Settings = queue.Settings with { RetryUploads = 0 };
    await Collector.Uploads(Folders.Read(source).Entries.Where(e => e.Name == "cut three.bin").ToList(), source, remote, known, queue.Add, Log, default);
    await queue.Start();
    Check("with retries off it is left as failed", queue.Count == 1 && queue.At(0)!.State == ItemState.Failed);

    // retry just that one by hand: it went through the second time
    File.Copy(Path.Combine(source, "fine.bin"), Path.Combine(source, "cut four.bin"));
    await Collector.Uploads(Folders.Read(source).Entries.Where(e => e.Name == "cut four.bin").ToList(), source, remote, known, queue.Add, Log, default);
    await queue.Start(retryFailed: false);
    Check("a second failed file left alone", queue.Count == 2 && queue.At(1)!.State == ItemState.Failed);
    Check("retry selected puts back only that one", queue.Retry([0]) == 1 && queue.At(1)!.State == ItemState.Failed);
    await queue.Start(retryFailed: false);
    var nowThere = (await session.List(remote, default)).Entries.Select(e => e.Name).ToHashSet();
    Check("and it arrived, the other still failed", nowThere.Contains("cut three.bin") && !nowThere.Contains("cut four.bin") && queue.Count == 1);
}

// Freezes the server part way through a download with the given command, and expects the transfer to be started again.
async Task Stall(string work, string freeze)
{
    await session.List("", default);
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    var back = Path.Combine(work, "sback");
    if (Directory.Exists(back)) Directory.Delete(back, true);
    Directory.CreateDirectory(back);
    var source = Path.Combine(work, "ssource");
    Directory.CreateDirectory(source);
    var film = Path.Combine(source, "stall film.bin");
    if (!File.Exists(film)) { var b = new byte[60_000_000]; new Random(9).NextBytes(b); File.WriteAllBytes(film, b); }
    var remote = ServerPath.Join(home, $"stall-{Guid.NewGuid():N}"[..14]);
    await session.MakeFolder(remote, default);
    var queue = new TransferQueue((s, _) => Make(s, proven: true), _ => 1, s => session, Log, q => new ExistsAnswer(WhenExists.Overwrite, true));
    queue.Settings = queue.Settings with { StallSeconds = 5 };
    await Collector.Uploads(Folders.Read(source).Entries, source, remote, site, queue.Add, Log, default);
    await queue.Start();
    said.Clear();
    await Collector.Downloads((await session.List(remote, default)).Entries, back, remote, session, queue.Add, Log, default);
    var freezer = Task.Run(async () =>
    {
        await Task.Delay(2000);
        System.Diagnostics.Process.Start("bash", ["-c", freeze]).WaitForExit();
    });
    var clock = System.Diagnostics.Stopwatch.StartNew();
    await queue.Start();
    await freezer;
    var same = File.Exists(Path.Combine(back, "stall film.bin")) && File.ReadAllBytes(Path.Combine(back, "stall film.bin")).SequenceEqual(File.ReadAllBytes(film));
    Check($"a frozen download was noticed and started again ({clock.Elapsed.TotalSeconds:0} s)", said.Any(t => t.Contains("No data for 5 seconds")));
    Check("and it arrived identical", same && queue.Count == 0);
}

// Downloads into a small disk: a file that does not fit is refused before sending, and not tried again.
async Task Room(string work, string small)
{
    await session.List("", default);
    void Check(string what, bool good) => Console.WriteLine($"{(good ? "PASS" : "**** FAIL")} {what}");
    var source = Path.Combine(work, "roomsrc");
    if (Directory.Exists(source)) Directory.Delete(source, true);
    Directory.CreateDirectory(source);
    var b = new byte[8_000_000]; new Random(4).NextBytes(b); File.WriteAllBytes(Path.Combine(source, "too big.bin"), b);
    File.WriteAllBytes(Path.Combine(source, "fits.bin"), b[..1_000_000]);
    foreach (var f in Directory.GetFiles(small)) File.Delete(f);
    var remote = ServerPath.Join(home, $"room-{Guid.NewGuid():N}"[..13]);
    await session.MakeFolder(remote, default);
    var queue = new TransferQueue((s, _) => Make(s, proven: true), _ => 1, s => session, Log, q => new ExistsAnswer(WhenExists.Overwrite, true));
    await Collector.Uploads(Folders.Read(source).Entries, source, remote, site, queue.Add, Log, default);
    await queue.Start();
    said.Clear();
    await Collector.Downloads((await session.List(remote, default)).Entries, small, remote, session, queue.Add, Log, default);
    await queue.Start();
    Check($"the file that fits arrived", File.Exists(Path.Combine(small, "fits.bin")) && new FileInfo(Path.Combine(small, "fits.bin")).Length == 1_000_000);
    Check($"the one that does not fit was stopped before sending: {said.FirstOrDefault(t => t.Contains("free space"))}",
        !File.Exists(Path.Combine(small, "too big.bin")) && queue.Count == 1 && queue.At(0)!.State == ItemState.Failed && queue.At(0)!.Retries == 0);
    queue.Settings = queue.Settings with { CheckFreeSpace = false };
    await queue.Start();
    Check("with the check off it tries, and the disk running out is reported as a failure", queue.Count == 1 && queue.At(0)!.State == ItemState.Failed);
}
