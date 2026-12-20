// Runs against a practice server. Usage: net <address> <port> <type> list [folder] | transfer <work folder>
using System.Security.Cryptography;
using ProTransfer;

var site = new Site { Name = "Practice", Address = args[0], Port = int.Parse(args[1]), Connection = Enum.Parse<ConnectionType>(args[2]), UserName = "tester" };
var quiet = args[3] == "transfer";
void Log(string text, LogKind kind) { if (!quiet || kind is LogKind.Problem or LogKind.Finished) Console.WriteLine($"  {kind,-8} {text}"); }
ServerSession Make(Site s, bool proven = false) => new(s, "practice", Log, _ => CertificateAnswer.TrustAlways, proven);

using var session = Make(site);
try
{
    await session.Connect(default);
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
    else await Transfers(args[4]);
    await session.Disconnect();
}
catch (ServerException e) { Console.WriteLine($"FAILED: {e.Message}"); }

async Task Transfers(string work)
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
    queue = new TransferQueue(s => Make(s, proven: true), s => session, Log, q => { asked++; return new ExistsAnswer(reply, forAll); });

    var remote = $"/test-{Guid.NewGuid():N}"[..14];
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
        File.CreateSymbolicLink($"/home/tester{remote}/set/link to precious", "../../precious");
    }
    var whole = (await session.List("/", default)).Entries.First(e => e.FullPath == remote);
    var left = await session.Delete(whole, default);
    Check($"deletes a full folder tree {string.Join("; ", left)}", left.Count == 0 && !(await Names("/")).Contains(whole.Name));
    Check("a link inside it was not followed", File.Exists("/home/tester/precious/keep me.txt"));
    Check("names from a server cannot escape", Collector.SafeName("../../x") == ".._.._x" && Collector.SafeName("..") == "_" && Collector.SafeName("con.txt") == "_con.txt" && Collector.SafeName("a:b?") == "a_b_");
}
