// Connects to a practice server and lists folders. Usage: net <address> <port> <type> [folder] [password]
using ProTransfer;

var site = new Site { Name = "Practice", Address = args[0], Port = int.Parse(args[1]), Connection = Enum.Parse<ConnectionType>(args[2]), UserName = "tester" };
var password = args.Length > 4 ? args[4] : "practice";
using var session = new ServerSession(site, password,
    (text, kind) => Console.WriteLine($"  {kind,-8} {text}"),
    q => { Console.WriteLine($"  ASKED: {q.Owner} {q.Expires:d} {q.Fingerprint[..12]} changed={q.Changed}"); return CertificateAnswer.TrustAlways; });
try
{
    await session.Connect(default);
    foreach (var folder in new[] { "", args.Length > 3 ? args[3] : "/", "/nope", "/" })
    {
        try
        {
            var listing = await session.List(folder, default);
            Console.WriteLine($"OK {listing.Path}: {Display.Totals(listing)}");
            foreach (var e in listing.Entries.Take(6)) Console.WriteLine($"     {(e.IsFolder ? "D" : "F")} {e.Name} | {e.Size} | {Display.Date(e.Modified)} | {e.Attributes}");
        }
        catch (ServerException e) { Console.WriteLine($"SAID: {e.Message} (lost={e.Lost}, connected={session.IsConnected})"); }
    }
    await session.Disconnect();
}
catch (ServerException e) { Console.WriteLine($"FAILED: {e.Message}"); }
