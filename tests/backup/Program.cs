using ProTransfer;
var root = new SiteGroup { Name = "Sites", Sites = [new Site { Name = "Box", Address = "10.0.0.5", UserName = "nick", EncryptedPassword = "secret pw" }] };
var path = "Path.Combine(Path.GetTempPath(), "t.ptbackup")";
SettingsBackup.Write(path, "goodpassword", root, [], new AppSettings { RetryUploads = 7 });
var bytes = File.ReadAllBytes(path);
Console.WriteLine(System.Text.Encoding.Latin1.GetString(bytes).Contains("secret pw") || System.Text.Encoding.Latin1.GetString(bytes).Contains("10.0.0.5") ? "FAIL readable" : "PASS nothing readable in the file");
var back = SettingsBackup.Read(path, "goodpassword");
Console.WriteLine(back.Root.Sites[0].EncryptedPassword == "secret pw" && back.Settings.RetryUploads == 7 ? "PASS comes back with the right password" : "FAIL round trip");
try { SettingsBackup.Read(path, "wrong"); Console.WriteLine("FAIL wrong password opened it"); } catch (InvalidDataException e) { Console.WriteLine("PASS wrong password: " + e.Message); }
bytes[^5] ^= 1; File.WriteAllBytes(path, bytes);
try { SettingsBackup.Read(path, "goodpassword"); Console.WriteLine("FAIL changed file opened"); } catch (InvalidDataException e) { Console.WriteLine("PASS changed file: " + e.Message); }
namespace ProTransfer { sealed class SiteGroup { public string Name { get; set; } = ""; public List<SiteGroup> Groups { get; set; } = []; public List<Site> Sites { get; set; } = []; } }
