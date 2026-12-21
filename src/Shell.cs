using System.Runtime.InteropServices;

namespace ProTransfer;

/// <summary>Hands work on this PC to Windows itself: the Recycle Bin, moving, properties and the Explorer menu.</summary>
static class Shell
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation
    {
        public IntPtr Window;
        public uint Action;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr Names;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref FileOperation operation);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool SHObjectProperties(IntPtr window, uint kind, string path, string? page);

    const uint Move = 1, Remove = 3;
    const ushort CanUndo = 0x40, AlreadyAsked = 0x10, WarnIfForGood = 0x4000, MakeFolders = 0x200;

    /// <summary>To the Recycle Bin. On a drive that has none, Windows warns that it would be for good.</summary>
    public static bool Recycle(IWin32Window owner, IEnumerable<string> paths) => Run(owner, Remove, paths, null, CanUndo | AlreadyAsked | WarnIfForGood);

    /// <summary>Windows shows the progress and asks about anything already there.</summary>
    public static bool MoveTo(IWin32Window owner, IEnumerable<string> paths, string folder) => Run(owner, Move, paths, folder, CanUndo | MakeFolders);

    static bool Run(IWin32Window owner, uint action, IEnumerable<string> paths, string? to, int flags)
    {
        var operation = new FileOperation
        {
            Window = owner.Handle,
            Action = action,
            From = string.Join('\0', paths) + "\0\0",
            To = to == null ? null : to + "\0\0",
            Flags = (ushort)flags,
        };
        return SHFileOperationW(ref operation) == 0 && !operation.Aborted;
    }

    public static void Properties(IWin32Window owner, string path) => SHObjectProperties(owner.Handle, 2, path, null);

    /// <summary>Opens a file to be changed: its "edit" program where Windows has one, otherwise whatever opens it.</summary>
    public static void Edit(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, Verb = "edit", WorkingDirectory = Path.GetDirectoryName(path) })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Open(path); }
    }

    public static void Open(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) })?.Dispose();

    // ---- the Explorer menu ----

    /// <summary>Only the last method is used. The others hold its place in the list.</summary>
    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        [PreserveSig] int GetUIObjectOf(IntPtr window, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] items, in Guid wanted, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? found);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint at, int first, int last, uint flags);
        [PreserveSig] int InvokeCommand(ref Invocation command);
        [PreserveSig] int GetCommandString(IntPtr command, uint flags, IntPtr reserved, IntPtr name, uint size);
    }

    /// <summary>Menus inside the menu, such as Send To, are filled through this one.</summary>
    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint at, int first, int last, uint flags);
        [PreserveSig] int InvokeCommand(ref Invocation command);
        [PreserveSig] int GetCommandString(IntPtr command, uint flags, IntPtr reserved, IntPtr name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr w, IntPtr l);
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr w, IntPtr l, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Invocation
    {
        public int Size;
        public uint Mask;
        public IntPtr Window, Command, Parameters, Folder;
        public int Show;
        public uint HotKey;
        public IntPtr Icon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHParseDisplayName(string name, IntPtr context, out IntPtr id, uint wanted, out uint found);
    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHBindToParent(IntPtr id, in Guid wanted, out IShellFolder folder, out IntPtr last);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr area);

    sealed class MenuHelper : NativeWindow, IDisposable
    {
        readonly IContextMenu3? menu;
        public MenuHelper(object menu)
        {
            this.menu = menu as IContextMenu3;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            const int initPopup = 0x117, drawItem = 0x2B, measureItem = 0x2C, menuChar = 0x120;
            if (menu != null && m.Msg is initPopup or drawItem or measureItem or menuChar &&
                menu!.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out var result) == 0)
            {
                m.Result = result;
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }

    /// <summary>Shows the menu that Explorer would show for these files. True when something was chosen.</summary>
    public static bool ExplorerMenu(IReadOnlyCollection<string> paths, Point at)
    {
        var ids = new List<IntPtr>();
        var popup = IntPtr.Zero;
        try
        {
            foreach (var path in paths)
            {
                SHParseDisplayName(path, IntPtr.Zero, out var id, 0, out _);
                ids.Add(id);
            }
            IShellFolder? folder = null;
            var names = ids.Select(id =>
            {
                SHBindToParent(id, typeof(IShellFolder).GUID, out folder, out var last); // all are in the same folder
                return last;
            }).ToArray();
            if (folder!.GetUIObjectOf(IntPtr.Zero, (uint)names.Length, names, typeof(IContextMenu).GUID, IntPtr.Zero, out var found) < 0 || found is not IContextMenu menu) return false;

            popup = CreatePopupMenu();
            if (menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0) < 0) return false;
            using var helper = new MenuHelper(found);
            const uint returnChoice = 0x100, rightButton = 0x2;
            var chosen = TrackPopupMenuEx(popup, returnChoice | rightButton, at.X, at.Y, helper.Handle, IntPtr.Zero);
            if (chosen <= 0) return false;
            var command = new Invocation { Size = Marshal.SizeOf<Invocation>(), Window = helper.Handle, Command = chosen - 1, Show = 1 };
            return menu.InvokeCommand(ref command) >= 0;
        }
        finally
        {
            if (popup != IntPtr.Zero) DestroyMenu(popup);
            foreach (var id in ids) Marshal.FreeCoTaskMem(id);
        }
    }
}
