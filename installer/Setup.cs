using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ProTransferSetup;

/// <summary>
/// Installs ProTransfer for the person signed in to Windows: no administrator needed.
/// Puts the program in their own Programs folder, adds Start menu and desktop shortcuts, gives saved queues and
/// backups the ProTransfer icon, and adds ProTransfer to Settings > Apps so it can be removed like any program.
/// Run with /uninstall to remove it again. Sites and settings are left in place, so a reinstall keeps them.
/// </summary>
static class Program
{
    public const string Name = "ProTransfer";
    public const string Version = "0.1.0";
    public const string Maker = "ProtrackerAdamdru";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
    public static string Exe => Path.Combine(Folder, "ProTransfer.exe");
    public static string Remover => Path.Combine(Folder, "Uninstall.exe");
    public static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ProTransfer.lnk");
    public static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ProTransfer.lnk");
    const string AppsKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProTransfer";

    [STAThread]
    static void Main(string[] args)
    {
        // Settings > Apps starts Uninstall.exe from the install folder, which cannot delete itself while it runs.
        // So it starts a copy of itself from the temp folder and leaves.
        if (args is ["/uninstall"] && Environment.ProcessPath is string self && Path.GetDirectoryName(self) is string from
            && string.Equals(Path.GetFullPath(from), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(Path.GetTempPath(), "ProTransfer Uninstall.exe");
            File.Copy(self, copy, true);
            Process.Start(new ProcessStartInfo(copy, "/uninstall /copy") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.Run(new SetupWindow(removing: args.Contains("/uninstall"), copy: args.Contains("/copy")));
    }

    public static bool Installed => File.Exists(Exe);

    public static bool Running => Process.GetProcessesByName("ProTransfer").Length > 0;

    public static void Install()
    {
        Directory.CreateDirectory(Folder);
        using (var source = typeof(Program).Assembly.GetManifestResourceStream("ProTransfer.exe")!)
        {
            var fresh = Exe + ".new";
            using (var target = File.Create(fresh)) source.CopyTo(target);
            File.Move(fresh, Exe, true);
        }
        if (Environment.ProcessPath is string self && !string.Equals(self, Remover, StringComparison.OrdinalIgnoreCase))
            File.Copy(self, Remover, true);

        Shortcut.Make(StartMenuLink, Exe, Folder, "Transfer files with FTP, FTPS and SFTP");
        Shortcut.Make(DesktopLink, Exe, Folder, "Transfer files with FTP, FTPS and SFTP");

        using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
        {
            FileType(classes, ".ptq", "ProTransfer.Queue", "ProTransfer queue");
            FileType(classes, ".ptbackup", "ProTransfer.Backup", "ProTransfer backup");
        }
        using (var apps = Registry.CurrentUser.CreateSubKey(AppsKey))
        {
            apps.SetValue("DisplayName", Name);
            apps.SetValue("DisplayVersion", Version);
            apps.SetValue("Publisher", Maker);
            apps.SetValue("DisplayIcon", $"\"{Exe}\",0");
            apps.SetValue("InstallLocation", Folder);
            apps.SetValue("UninstallString", $"\"{Remover}\" /uninstall");
            apps.SetValue("NoModify", 1, RegistryValueKind.DWord);
            apps.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            apps.SetValue("EstimatedSize", (int)((new FileInfo(Exe).Length + new FileInfo(Remover).Length) / 1024), RegistryValueKind.DWord);
        }
        IconsChanged();
    }

    static void FileType(RegistryKey classes, string extension, string kind, string description)
    {
        using (var ext = classes.CreateSubKey(extension)) ext.SetValue("", kind);
        using var type = classes.CreateSubKey(kind);
        type.SetValue("", description);
        using var icon = type.CreateSubKey("DefaultIcon");
        icon.SetValue("", $"\"{Exe}\",0");
    }

    public static void Remove()
    {
        foreach (var link in new[] { StartMenuLink, DesktopLink }) TryDelete(link);
        using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true))
        {
            if (classes != null)
            {
                foreach (var (extension, kind) in new[] { (".ptq", "ProTransfer.Queue"), (".ptbackup", "ProTransfer.Backup") })
                {
                    // Only take back a file type that still points at ProTransfer.
                    string? now;
                    using (var ext = classes.OpenSubKey(extension)) now = ext?.GetValue("") as string;
                    if (now == kind) classes.DeleteSubKeyTree(extension, false);
                    classes.DeleteSubKeyTree(kind, false);
                }
            }
        }
        Registry.CurrentUser.DeleteSubKeyTree(AppsKey, false);
        TryDelete(Exe);
        TryDelete(Remover);
        try { if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder); }
        catch (IOException) { }
        IconsChanged();
    }

    static void TryDelete(string path)
    {
        for (var tries = 0; tries < 10; tries++)
        {
            try { File.Delete(path); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(300); } // Uninstall.exe may still be closing
        }
    }

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
    static void IconsChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED

    /// <summary>The copy in the temp folder is removed a few seconds after it closes.</summary>
    public static void TidyCopy()
    {
        if (Environment.ProcessPath is not string self) return;
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 4 >nul & del \"{self}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

/// <summary>Windows shortcuts (.lnk files), made through Windows' own shell link object.</summary>
static class Shortcut
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, int mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }

    public static void Make(string link, string target, string folder, string description)
    {
        var shell = (IShellLinkW)new ShellLink();
        try
        {
            shell.SetPath(target);
            shell.SetWorkingDirectory(folder);
            shell.SetDescription(description);
            shell.SetIconLocation(target, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            ((IPersistFile)shell).Save(link, true);
        }
        finally { Marshal.ReleaseComObject(shell); }
    }
}

/// <summary>The one Setup window: a banner, a line or two of words, and the buttons. Follows Windows' light or dark.</summary>
sealed class SetupWindow : Form
{
    static readonly bool Dark = WindowsIsDark();
    static Color Back => Dark ? Color.FromArgb(27, 30, 36) : Color.White;
    static Color Ink => Dark ? Color.FromArgb(227, 231, 238) : Color.FromArgb(27, 31, 36);
    static Color Heading => Dark ? Color.FromArgb(110, 178, 240) : Color.FromArgb(24, 95, 165);
    static Color ButtonBack => Dark ? Color.FromArgb(43, 48, 57) : Color.FromArgb(240, 242, 245);
    static Color ButtonEdge => Dark ? Color.FromArgb(69, 76, 88) : Color.FromArgb(200, 205, 212);
    static readonly Color[] Copper =
    [
        Color.FromArgb(194, 56, 156), Color.FromArgb(232, 52, 74), Color.FromArgb(240, 122, 42), Color.FromArgb(245, 192, 46),
        Color.FromArgb(139, 212, 58), Color.FromArgb(46, 211, 168), Color.FromArgb(42, 176, 239), Color.FromArgb(107, 92, 240),
    ];

    readonly bool removing, copy;
    readonly Label title = new() { AutoSize = true, Font = new Font("Segoe UI", 10, FontStyle.Bold), UseMnemonic = false };
    readonly Label words = new() { AutoSize = false, UseMnemonic = false };
    readonly Button main = new(), other = new();
    readonly Image? banner;
    Action? onMain;

    public SetupWindow(bool removing, bool copy)
    {
        this.removing = removing;
        this.copy = copy;
        Text = removing ? "Remove ProTransfer" : "ProTransfer Setup";
        Font = new Font("Segoe UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        using (var icon = typeof(Program).Assembly.GetManifestResourceStream("ProTransfer.ico")) if (icon != null) Icon = new Icon(icon);
        using (var picture = typeof(Program).Assembly.GetManifestResourceStream("Banner.jpg")) if (picture != null) banner = Image.FromStream(picture);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(520, 330);
        BackColor = Back;
        ForeColor = Ink;

        var top = new Panel { Bounds = new Rectangle(0, 0, 520, 150) };
        top.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (banner != null) g.DrawImage(banner, top.ClientRectangle);
            else g.Clear(Color.FromArgb(10, 12, 20));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var big = new Font("Segoe UI", 26, FontStyle.Bold);
            using var small = new Font("Segoe UI", 10);
            g.DrawString("ProTransfer", big, Brushes.White, 22, 38);
            using var grey = new SolidBrush(Color.FromArgb(185, 192, 205));
            g.DrawString($"Version {Program.Version}", small, grey, 26, 92);
        };
        var stripe = new Panel { Bounds = new Rectangle(0, 150, 520, 3) };
        stripe.Paint += (_, e) =>
        {
            if (stripe.Width < 2) return;
            using var brush = new LinearGradientBrush(stripe.ClientRectangle, Copper[0], Copper[^1], 0f)
            {
                InterpolationColors = new ColorBlend { Colors = Copper, Positions = [.. Enumerable.Range(0, Copper.Length).Select(i => i / (float)(Copper.Length - 1))] },
            };
            e.Graphics.FillRectangle(brush, stripe.ClientRectangle);
        };
        title.Location = new Point(24, 172);
        title.ForeColor = Heading;
        words.Bounds = new Rectangle(24, 200, 472, 70);
        main.Bounds = new Rectangle(270, 284, 130, 30);
        other.Bounds = new Rectangle(410, 284, 90, 30);
        foreach (var button in new[] { main, other })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = ButtonBack;
            button.ForeColor = Ink;
            button.FlatAppearance.BorderColor = ButtonEdge;
        }
        main.Click += (_, _) => onMain?.Invoke();
        other.Click += (_, _) => Close();
        Controls.AddRange([top, stripe, title, words, main, other]);
        AcceptButton = main;
        CancelButton = other;
        FormClosed += (_, _) => { if (this.copy) Program.TidyCopy(); };

        if (removing) AskRemove(); else AskInstall();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var on = Dark ? 1 : 0;
        try { DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    void Show(string heading, string text, string mainText, Action? next, string otherText)
    {
        title.Text = heading;
        words.Text = text;
        main.Text = mainText;
        main.Visible = next != null;
        onMain = next;
        other.Text = otherText;
        (next != null ? main : other).Focus();
    }

    void AskInstall()
    {
        if (Program.Installed)
            Show("ProTransfer is already installed", "Install puts this version in its place.\nYour sites and settings are kept.", "Install", Install, "Cancel");
        else
            Show("Install ProTransfer", "ProTransfer will be installed for you on this PC,\nwith a Start menu entry and a desktop shortcut.", "Install", Install, "Cancel");
    }

    void Install()
    {
        if (Program.Running) { Show("Please close ProTransfer first", "ProTransfer is open. Close it, then press Try Again.", "Try Again", Install, "Cancel"); return; }
        try
        {
            UseWaitCursor = true;
            Program.Install();
            Show("ProTransfer is installed", "You can find it in the Start menu and on your desktop.", "Open ProTransfer", OpenAndClose, "Close");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or System.Security.SecurityException)
        {
            Show("ProTransfer could not be installed", e.Message, "Try Again", Install, "Close");
        }
        finally { UseWaitCursor = false; }
    }

    void OpenAndClose()
    {
        Process.Start(new ProcessStartInfo(Program.Exe) { UseShellExecute = true, WorkingDirectory = Program.Folder });
        Close();
    }

    void AskRemove() =>
        Show("Remove ProTransfer", "ProTransfer will be removed from this PC.\nYour sites and settings are kept, in case you install it again.", "Remove", Remove, "Cancel");

    void Remove()
    {
        if (Program.Running) { Show("Please close ProTransfer first", "ProTransfer is open. Close it, then press Try Again.", "Try Again", Remove, "Cancel"); return; }
        try
        {
            UseWaitCursor = true;
            Program.Remove();
            Show("ProTransfer has been removed", "", "", null, "Close");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Show("ProTransfer could not be removed", e.Message, "Try Again", Remove, "Close");
        }
        finally { UseWaitCursor = false; }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (System.Security.SecurityException) { return false; }
    }
}
