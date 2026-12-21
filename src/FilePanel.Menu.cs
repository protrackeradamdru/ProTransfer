namespace ProTransfer;

/// <summary>The right-click menu and its shortcut keys.</summary>
sealed partial class FilePanel
{
    readonly ContextMenuStrip menu = new() { Renderer = new FlatRenderer() };
    readonly Dictionary<Keys, (Action Run, Func<bool> Ready)> shortcuts = [];

    void BuildMenu()
    {
        menu.Opening += (_, _) => FillMenu();
        list.ContextMenuStrip = menu;
        FillMenu(); // so the shortcut keys work before the menu has ever been opened
        list.AfterLabelEdit += Renamed;
    }

    /// <summary>Made afresh each time it opens, because the two kinds of side differ a little.</summary>
    void FillMenu()
    {
        menu.Items.Clear();
        shortcuts.Clear();
        bool Some() => Folder != null && list.SelectedIndices.Count > 0 && Selected().Count > 0;
        bool Crossing() => canTransfer && Some();
        bool InFolder() => Folder != null;

        Add("Transfer Selected", Keys.Control | Keys.T, () => TransferWanted?.Invoke(true), Crossing);
        Add("Queue Selected", Keys.Control | Keys.Q, () => TransferWanted?.Invoke(false), Crossing);
        Later("Advanced Transfer");
        Line();
        Later("Enqueue");
        Line();
        if (!serverSide)
        {
            Add("Explorer Menu...", Keys.None, ShowExplorerMenu, Some);
            Line();
        }
        Add("Open", Keys.Control | Keys.O, OpenSelected, Some);
        // Its key is kept on the PC side too, since the menu is only made afresh when opened; it does nothing there.
        Add("Edit", Keys.Control | Keys.E, () => EditWanted?.Invoke(Selected()[0]), () => serverSide && Some() && Selected() is [{ IsFolder: false }]);
        if (!serverSide) menu.Items[^1].Visible = false;
        Add("Move", Keys.Control | Keys.M, MoveSelected, Some);
        Add("Delete", Keys.Delete, DeleteSelected, Some);
        Add("Rename", Keys.F2, StartRename, Some);
        Add("Properties", Keys.None, ShowProperties, Some);
        Line();
        var choose = new ToolStripMenuItem("Select") { Enabled = listing != null };
        menu.Items.Add(choose);
        Inside(choose, "Select All", Keys.Control | Keys.A, () => SelectWhere(_ => true, keep: false));
        Inside(choose, "Select by Pattern...", Keys.Add, () => SelectByPattern(add: true));
        Inside(choose, "Unselect by Pattern...", Keys.Subtract, () => SelectByPattern(add: false));
        Inside(choose, "Invert Selection", Keys.Multiply, InvertSelection);
        Sub("Copy to Clipboard", ("Name", () => Copy(e => e.Name), false), ("Full Path", () => Copy(e => e.FullPath), false)).Enabled = Some();
        Later("Commands");
        Line();
        Sub("Sort By", ("Name", () => SortByColumn(0), sortBy == SortBy.Name), ("Size", () => SortByColumn(1), sortBy == SortBy.Size), ("Date Modified", () => SortByColumn(2), sortBy == SortBy.Date)).Enabled = listing != null;
        Line();
        Add("Make Folder", Keys.Insert, MakeFolder, InFolder);
        Add("New File", Keys.Control | Keys.Shift | Keys.Insert, MakeFile, InFolder);
        Line();
        Add("Refresh", Keys.F5, Reload, () => listing != null);

        void Add(string text, Keys keys, Action run, Func<bool> ready)
        {
            var item = new ToolStripMenuItem(text, null, (_, _) => run()) { Enabled = ready() };
            if (keys != Keys.None)
            {
                item.ShortcutKeyDisplayString = keys switch
                {
                    Keys.Delete => "Delete",
                    Keys.Insert => "Insert",
                    Keys.Control | Keys.Shift | Keys.Insert => "Ctrl+Shift+Insert",
                    _ => (keys.HasFlag(Keys.Control) ? "Ctrl+" : "") + (keys & Keys.KeyCode),
                };
                shortcuts[keys] = (run, ready);
            }
            menu.Items.Add(item);
        }
        void Inside(ToolStripMenuItem parent, string text, Keys keys, Action run)
        {
            var display = keys switch { Keys.Add => "Num +", Keys.Subtract => "Num -", Keys.Multiply => "Num *", _ => "Ctrl+A" };
            parent.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => run()) { ShortcutKeyDisplayString = display });
            shortcuts[keys] = (run, () => listing != null);
        }
        ToolStripMenuItem Sub(string text, params (string Text, Action Run, bool Ticked)[] inside)
        {
            var item = new ToolStripMenuItem(text);
            foreach (var (name, run, ticked) in inside) item.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => run()) { Checked = ticked });
            menu.Items.Add(item);
            return item;
        }
        void Later(string text) => menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false });
        void Line() => menu.Items.Add(new ToolStripSeparator());
    }

    /// <summary>Only called while the list has the keyboard, so typing in the path box or a name is never mistaken for a command.</summary>
    public bool RunShortcut(Keys keys)
    {
        if (list.LabelEdit || !shortcuts.TryGetValue(keys, out var command)) return false;
        if (command.Ready()) command.Run();
        return true;
    }

    // ---- what the items do ----

    static string lastPattern = "*.*";

    void SelectByPattern(bool add)
    {
        if (!add)
        {
            if (TextWindow.Ask(this, scale, "Unselect by Pattern", "Names to match, such as *.mp3 or *.flac;*.mp3", lastPattern, "Unselect") is string answer && answer.Trim().Length > 0)
            {
                lastPattern = answer.Trim();
                UnselectWhere(Matcher(lastPattern));
            }
            return;
        }
        // Stays open after Select, so what was picked can be sent on from the same window.
        var choice = PatternWindow.Show(this, scale, lastPattern, canTransfer, pattern =>
        {
            lastPattern = pattern;
            SelectWhere(Matcher(pattern), keep: true);
            return Selected();
        });
        if (choice is bool now) TransferWanted?.Invoke(now);
    }

    /// <summary>Wildcards as in Windows: * for any run of letters, ? for one, several split by ; and "*.*" for everything.</summary>
    static Func<Entry, bool> Matcher(string pattern)
    {
        var masks = pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => new System.Text.RegularExpressions.Regex(m is "*.*" ? "" : "^" + System.Text.RegularExpressions.Regex.Escape(m).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            .ToList();
        return e => masks.Any(m => m.IsMatch(e.Name));
    }

    /// <summary>Selects the entries that match; Parent Directory is never selected.</summary>
    void SelectWhere(Func<Entry, bool> match, bool keep)
    {
        list.BeginUpdate();
        if (!keep) list.SelectedIndices.Clear();
        for (var i = 0; i < list.VirtualListSize; i++)
            if (EntryAt(i) is Entry e && match(e)) list.SelectedIndices.Add(i);
        list.EndUpdate();
        list.Focus();
    }

    void UnselectWhere(Func<Entry, bool> match)
    {
        list.BeginUpdate();
        foreach (var i in list.SelectedIndices.Cast<int>().ToList())
            if (EntryAt(i) is Entry e && match(e)) list.SelectedIndices.Remove(i);
        list.EndUpdate();
        list.Focus();
    }

    void InvertSelection()
    {
        var was = list.SelectedIndices.Cast<int>().ToHashSet();
        list.BeginUpdate();
        list.SelectedIndices.Clear();
        for (var i = 0; i < list.VirtualListSize; i++)
            if (!was.Contains(i) && EntryAt(i) is Entry) list.SelectedIndices.Add(i);
        list.EndUpdate();
        list.Focus();
    }

    string Describe(List<Entry> chosen)
    {
        if (chosen.Count == 1) return chosen[0].IsFolder && !chosen[0].IsLink ? $"the folder {chosen[0].Name} and everything in it" : chosen[0].Name;
        var folders = chosen.Count(e => e.IsFolder && !e.IsLink);
        return folders == 0 ? $"these {chosen.Count} files" : $"these {chosen.Count} items, with everything inside the folders";
    }

    /// <summary>Does something to the server, then reads the folder again. Trouble goes in the log.</summary>
    async Task Change(Func<ServerSession, CancellationToken, Task> work, string? selectAfter = null)
    {
        if (session is not ServerSession server || working != null) return;
        using var stopper = StartWork();
        try { await Task.Run(() => work(server, stopper.Token)); }
        catch (OperationCanceledException) { LostConnection(server, "Stopped, so the connection was closed", connectAgain: false); }
        catch (ServerException e) when (e.Lost) { LostConnection(server, e.Message); }
        catch (ServerException e) { Log(e.Message, LogKind.Problem); }
        finally { EndWork(stopper); }
        if (session == server && serverSide) Open(CurrentPath, selectAfter);
    }

    /// <summary>The same for this PC.</summary>
    void ChangeHere(Action work, string? selectAfter = null)
    {
        try { work(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            log.Write($"[{side}] {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem);
        }
        Open(CurrentPath, selectAfter);
    }

    void ShowExplorerMenu()
    {
        var paths = Selected().Select(e => e.FullPath).ToList();
        ChangeHere(() => Shell.ExplorerMenu(paths, Cursor.Position));
    }

    void OpenSelected()
    {
        var first = Selected()[0];
        if (first.IsFolder) { Open(first.FullPath); return; }
        if (serverSide)
        {
            ViewWanted?.Invoke(first); // fetched to a folder for passing looks, then opened
            return;
        }
        try { Shell.Open(first.FullPath); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { log.Write($"[{side}] {first.Name}: {e.Message}", LogKind.Problem); }
    }

    async void MoveSelected()
    {
        var chosen = Selected();
        var what = chosen.Count == 1 ? chosen[0].Name : $"{chosen.Count} items";
        if (TextWindow.Ask(this, scale, "Move", $"Move {what} to this folder:", CurrentPath, "Move") is not string typed) return;
        if (!serverSide)
        {
            ChangeHere(() =>
            {
                var folder = Folders.Resolve(typed, CurrentPath);
                if (folder != CurrentPath) Shell.MoveTo(FindForm()!, chosen.Select(e => e.FullPath), folder);
            });
            return;
        }
        var target = ServerPath.Resolve(typed, CurrentPath);
        if (target == CurrentPath) return;
        await Change(async (server, stop) =>
        {
            foreach (var entry in chosen)
            {
                if (target == entry.FullPath || target.StartsWith(entry.FullPath + "/")) throw new ServerException($"{entry.Name} cannot be moved inside itself", lost: false);
                await server.Rename(entry.FullPath, ServerPath.Join(target, entry.Name), stop);
            }
        });
    }

    async void DeleteSelected()
    {
        var chosen = Selected();
        var question = serverSide
            ? $"Delete {Describe(chosen)} from the server?\n\nThis cannot be undone."
            : $"Move {Describe(chosen)} to the Recycle Bin?";
        if (SettingsStore.Now.AskDelete && MessageBox.Show(FindForm(), question, "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.None, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
        if (!serverSide)
        {
            ChangeHere(() => Shell.Recycle(FindForm()!, chosen.Select(e => e.FullPath)));
            return;
        }
        await Change(async (server, stop) =>
        {
            foreach (var entry in chosen)
                foreach (var problem in await server.Delete(entry, stop)) Log($"Not deleted: {problem}", LogKind.Problem);
        });
    }

    Entry? renaming;

    void StartRename()
    {
        var first = Selected()[0];
        var index = list.FocusedItem is { Selected: true } focused && EntryAt(focused.Index) is Entry at ? focused.Index : IndexOf(first);
        renaming = EntryAt(index);
        if (renaming == null) return;
        list.LabelEdit = true; // only for this moment, so a slow second click never starts a rename by accident
        list.Items[index].BeginEdit();
        if (!renaming.IsFolder) Native.MarkName(list, Path.GetFileNameWithoutExtension(renaming.Name).Length);
    }

    int IndexOf(Entry entry) => listing == null ? -1 : listing.Entries.IndexOf(entry) + Offset;

    void Renamed(object? sender, LabelEditEventArgs e)
    {
        e.CancelEdit = true; // the folder is read again instead
        var (entry, name) = (renaming, e.Label?.Trim());
        renaming = null;
        BeginInvoke(async () =>
        {
            list.LabelEdit = false;
            if (entry == null || string.IsNullOrEmpty(name) || name == entry.Name) return;
            if (!GoodName(name)) return;
            if (serverSide)
            {
                var to = ServerPath.Join(ServerPath.Split(entry.FullPath).Folder, name);
                await Change((server, stop) => server.Rename(entry.FullPath, to, stop), to);
            }
            else
            {
                var to = Path.Combine(Path.GetDirectoryName(entry.FullPath)!, name);
                ChangeHere(() =>
                {
                    if (entry.IsFolder) Directory.Move(entry.FullPath, to);
                    else File.Move(entry.FullPath, to); // refuses when the new name is taken
                }, to);
            }
        });
    }

    /// <summary>A plain name, not a path, with nothing in it that the place cannot store.</summary>
    bool GoodName(string name)
    {
        if (name is not ("." or "..") && (serverSide ? !name.Contains('/') : name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)) return true;
        log.Write($"[{side}] {name} cannot be used as a name", LogKind.Problem);
        return false;
    }

    async void ShowProperties()
    {
        var first = Selected()[0];
        if (!serverSide) { Shell.Properties(FindForm()!, first.FullPath); return; }
        if (ServerProperties.Ask(this, scale, first) is string mode)
            await Change((server, stop) => server.SetPermissions(first.FullPath, mode, stop), first.FullPath);
    }

    void Copy(Func<Entry, string> part)
    {
        var text = string.Join(Environment.NewLine, Selected().Select(part));
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { log.Write($"[{side}] The clipboard is being used by another program", LogKind.Problem); }
    }

    async void MakeFolder()
    {
        if (TextWindow.Ask(this, scale, "Make Folder", "Name of the new folder:", "New Folder", "Make") is not string name || !GoodName(name)) return;
        if (serverSide)
        {
            var path = ServerPath.Join(CurrentPath, name);
            await Change((server, stop) => server.NewFolder(path, stop), path);
        }
        else
        {
            var path = Path.Combine(CurrentPath, name);
            ChangeHere(() =>
            {
                if (Path.Exists(path)) throw new IOException($"{name} is already there");
                Directory.CreateDirectory(path);
            }, path);
        }
    }

    async void MakeFile()
    {
        if (TextWindow.Ask(this, scale, "New File", "Name of the new file:", "New File.txt", "Make") is not string name || !GoodName(name)) return;
        if (serverSide)
        {
            var path = ServerPath.Join(CurrentPath, name);
            await Change((server, stop) => server.NewFile(path, stop), path);
        }
        else
        {
            var path = Path.Combine(CurrentPath, name);
            ChangeHere(() => new FileStream(path, FileMode.CreateNew).Dispose(), path);
        }
    }
}
