namespace ProTransfer;

sealed class MainForm : Form
{
    readonly FilePanel left, right;
    readonly SplitContainer rows, top, bottom;
    readonly SiteStore sites = new();
    readonly SettingsStore settings = new();
    FilePanel active;

    public MainForm()
    {
        _ = Task.Run(TidyViewFolder);
        Text = "ProTransfer";
        Icon = Pictures.Window();
        Font = new Font("Segoe UI", 9);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(S(1370), S(740));
        MinimumSize = new Size(S(800), S(500));
        KeyPreview = true;

        log = new LogBox();
        log.MouseDoubleClick += (_, _) => OpenLogWindow();
        left = new FilePanel(S, log, "L");
        right = new FilePanel(S, log, "R");
        active = left;
        left.Activated += (_, _) => Activate(left);
        right.Activated += (_, _) => Activate(right);
        foreach (var panel in new[] { left, right })
        {
            panel.ConnectMenuOpening += items => FillConnectMenu(items, panel);
            panel.Connected += site => HasConnected(panel, site, log);
            panel.TransferWanted += startNow => Transfer(panel, startNow);
            panel.ViewWanted += entry => View(panel, entry);
            panel.EditWanted += entry => Edit(panel, entry);
            panel.StartWanted += StartQueue;
            panel.PauseWanted += PauseQueue;
            panel.StateChanged += UpdateTransferButtons;
        }

        queue = new TransferQueue(MakeTransferSession,
            site => (sites.Find(site.Id) ?? site).Threads, // as set now, also when that was changed after connecting
            site => new[] { left, right }.Select(p => p.AnySession).FirstOrDefault(s => s?.Site.Id == site.Id), log.Write,
            question => IsHandleCreated ? Invoke(() => ExistsWindow.Ask(this, question)) : new ExistsAnswer(null, false));
        queue.Finished += () => BeginInvoke(AfterQueue);
        queue.Arrived += (onServer, folder, entry) => { lock (arrivals) arrivals.Add((onServer, folder, entry)); };
        queueList = new QueueList(queue, S);
        queueList.ContextMenuStrip = MakeQueueMenu();

        top = Split(Orientation.Vertical, left, right);
        bottom = Split(Orientation.Vertical, queueList, log);
        rows = Split(Orientation.Horizontal, top, bottom);
        // The divider runs straight down the window, as one line.
        top.SplitterMoved += (_, _) => Match(top, bottom);
        bottom.SplitterMoved += (_, _) => Match(bottom, top);

        var menu = MakeMenu();
        Controls.Add(rows);
        Controls.Add(bar = new BottomBar(S));
        Controls.Add(menu);
        Controls.Add(new Theme.Stripe { Height = Math.Max(3, S(3)) }); // the copper bars, above the menu
        MainMenuStrip = menu;
        Activate(left);

        if (sites.Load() is string problem) log.Write(problem, LogKind.Problem);
        settings.Load();
        Speed.Percent = settings.Current.SpeedPercent;
        var logColours = LogBox.CurrentColours();
        Theme.Changed += () =>
        {
            log.Recolour(logColours);
            logColours = LogBox.CurrentColours();
        };
        Theme.Dress(this);
        Theme.Use(settings.Current.Look);
        logColours = LogBox.CurrentColours();
        queue.Settings = settings.Current;
        UseLogFile();
        beat.Tick += (_, _) => Beat();
        beat.Start();
    }

    // ---- transfers ----

    readonly TransferQueue queue;
    readonly QueueList queueList;
    readonly BottomBar bar;
    readonly LogBox log;
    readonly System.Windows.Forms.Timer beat = new() { Interval = 200 };
    readonly List<(bool OnServer, string Folder, Entry Entry)> arrivals = [];
    CancellationTokenSource? collecting;
    bool startWhenCollected;

    /// <summary>For anything nobody foresaw: a line in the log, and the details in a file that can be sent for help.</summary>
    public void NoteProblem(Exception e)
    {
        log.Write($"Something went wrong: {e.Message.ReplaceLineEndings(" ")}", LogKind.Problem);
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProTransfer");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "problems.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{e}\n\n");
        }
        catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
    }

    LogWindow? logWindow;

    void OpenLogWindow()
    {
        if (logWindow is { IsDisposed: false }) logWindow.Activate();
        else
        {
            logWindow = new LogWindow(log, S);
            logWindow.Location = new Point(Left + (Width - logWindow.Width) / 2, Top + (Height - logWindow.Height) / 2);
            logWindow.Show(this);
        }
        log.Select(log.TextLength, 0); // the double click marks a word, which would stop the log following along
    }

    /// <summary>Refreshes the queue, the bottom bar and the arrivals together, a few times a second however fast files go.</summary>
    void Beat()
    {
        queueList.UpdateNow();
        bar.Show(queue.Snapshot());
        KeepQueue();
        UpdateTransferButtons();
        List<(bool OnServer, string Folder, Entry Entry)> fresh;
        lock (arrivals)
        {
            if (arrivals.Count == 0) return;
            fresh = [.. arrivals];
            arrivals.Clear();
        }
        foreach (var panel in new[] { left, right })
            foreach (var onServer in new[] { true, false })
                panel.ShowArrivals(onServer, fresh.Where(a => a.OnServer == onServer).Select(a => (a.Folder, a.Entry)));
    }

    void UpdateTransferButtons()
    {
        if (queue == null) return; // still being built
        var running = queue.IsRunning || collecting != null;
        var ready = left.Folder != null && right.Folder != null && left.IsServerSide != right.IsServerSide && (left.Session ?? right.Session) != null;
        foreach (var panel in new[] { left, right }) panel.SetTransferState(ready, queue.Count > 0 && !queue.IsRunning, running);
    }

    /// <summary>Only for a server already logged in to, so anything new about its certificate is refused rather than asked.</summary>
    ServerSession MakeTransferSession(Site site, int number) =>
        new(site, Secret.Decrypt(site.EncryptedPassword) ?? "", (text, kind) => log.Write($"[Q{(number > 0 ? number : "")}] {text}", kind), _ => CertificateAnswer.Refuse, proven: true);

    async void Transfer(FilePanel from, bool startNow)
    {
        var to = from == left ? right : left;
        var chosen = from.Selected();
        if (chosen.Count == 0 || from.Folder is not string source || to.Folder is not string target || collecting != null) return;
        if ((from.Session ?? to.Session) is not ServerSession server || from.IsServerSide == to.IsServerSide) return;

        collecting = new CancellationTokenSource();
        startWhenCollected = startNow;
        var stop = collecting.Token;
        void Add(List<QueueItem> items)
        {
            queue.Add(items);
            if (startNow && items.Count > 0) _ = queue.Start(); // no need to wait until a big folder has been looked through
        }
        try
        {
            if (to.IsServerSide) await Task.Run(() => Collector.Uploads(chosen, source, target, server.SiteForMore, Add, log.Write, stop));
            else await Task.Run(() => Collector.Downloads(chosen, target, source, server, Add, log.Write, stop));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is ServerException or IOException or UnauthorizedAccessException) { log.Write(e.Message, LogKind.Problem); }
        finally
        {
            collecting.Dispose();
            collecting = null;
        }
        if (startWhenCollected) StartQueue(); // in case the queue ran dry while the last folder was being read
    }

    /// <summary>Where files fetched only to be looked at go. Each gets a folder of its own, so names never clash.</summary>
    static readonly string viewFolder = Path.Combine(Path.GetTempPath(), "ProTransfer", "Open");

    /// <summary>Fetches a server file to this PC, ahead of the rest of the queue, and opens it with whatever Windows uses for it.</summary>
    void View(FilePanel panel, Entry entry)
    {
        if (panel.Session is not ServerSession server) return;
        var folder = Path.Combine(viewFolder, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var item = new QueueItem
        {
            Upload = false,
            RemotePath = entry.FullPath,
            LocalPath = Path.Combine(folder, Collector.SafeName(entry.Name)),
            Site = server.SiteForMore,
            BaseFolder = folder,
            Size = entry.Size,
            WhenDone = path => BeginInvoke(() =>
            {
                try { Shell.Open(path); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { log.Write($"{entry.Name}: {e.Message}", LogKind.Problem); }
            }),
        };
        queue.Add([item], first: true);
        StartQueue();
    }

    // ---- editing a server file ----

    readonly List<FileSystemWatcher> editWatchers = [];

    /// <summary>Fetches the file, opens it in an editor, and sends it back to the same place each time it is saved.</summary>
    void Edit(FilePanel panel, Entry entry)
    {
        if (panel.Session is not ServerSession server) return;
        var folder = Path.Combine(viewFolder, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var local = Path.Combine(folder, Collector.SafeName(entry.Name));
        var site = server.SiteForMore;
        var item = new QueueItem
        {
            Upload = false, RemotePath = entry.FullPath, LocalPath = local, Site = site, BaseFolder = folder, Size = entry.Size,
            WhenDone = path => BeginInvoke(() =>
            {
                Watch(path);
                try { Shell.Edit(path); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { log.Write($"{entry.Name}: {e.Message}", LogKind.Problem); }
            }),
        };
        queue.Add([item], first: true);
        StartQueue();

        void Watch(string path)
        {
            var sent = Fingerprint(path);
            var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, IncludeSubdirectories = false };
            System.Windows.Forms.Timer? settle = null;
            void Changed()
            {
                // Editors often write a file in several steps, so wait until it has been still for a second.
                settle?.Stop();
                settle ??= new System.Windows.Forms.Timer { Interval = 1000 };
                settle.Tick -= Send;
                settle.Tick += Send;
                settle.Start();
            }
            void Send(object? sender, EventArgs e)
            {
                settle!.Stop();
                var now = Fingerprint(path);
                if (now == null || now == sent) return;
                sent = now;
                log.Write($"{entry.Name} was saved, so it is being sent back to the server", LogKind.Command);
                queue.Add([new QueueItem { Upload = true, LocalPath = path, RemotePath = entry.FullPath, Site = site, BaseFolder = ServerPath.Split(entry.FullPath).Folder, Size = new FileInfo(path).Length, Replace = true }], first: true);
                StartQueue();
            }
            watcher.Changed += (_, e) => { if (e.FullPath == path) BeginInvoke(Changed); };
            watcher.Created += (_, e) => { if (e.FullPath == path) BeginInvoke(Changed); };
            watcher.Renamed += (_, e) => { if (e.FullPath == path) BeginInvoke(Changed); };
            watcher.EnableRaisingEvents = true;
            editWatchers.Add(watcher);
        }

        static string? Fingerprint(string path)
        {
            try { return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // still being written
        }
    }

    /// <summary>Clears out files fetched for a look more than a day ago.</summary>
    static void TidyViewFolder()
    {
        try
        {
            foreach (var old in new DirectoryInfo(viewFolder).GetDirectories())
                if (old.CreationTimeUtc < DateTime.UtcNow.AddDays(-1))
                    try { old.Delete(true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still open in something
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void StartQueue() => _ = queue.Start();

    void PauseQueue()
    {
        startWhenCollected = false;
        collecting?.Cancel();
        queue.Pause();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (queue.IsRunning && e.CloseReason == CloseReason.UserClosing && settings.Current.AskCloseWhileTransferring &&
            Ask.Show(this, "Files are still being transferred. Stop and close?", "ProTransfer", MessageBoxButtons.YesNo, MessageBoxIcon.None, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            e.Cancel = true;
        else
        {
            PauseQueue();
            KeepQueue(now: true);
            RememberFolder();
        }
        base.OnFormClosing(e);
    }

    // ---- keeping the queue on disk ----

    int keptVersion = -1;
    DateTime keptAt;
    Task keeping = Task.CompletedTask;
    /// <summary>This run's own auto-save, made when the queue first has something in it.</summary>
    string? keptPath;

    /// <summary>Saves the queue after each change, at most once a second, so nothing is lost if the PC goes off.</summary>
    void KeepQueue(bool now = false)
    {
        if (!restoreDecided || queue.Version == keptVersion || !now && (!keeping.IsCompleted || DateTime.UtcNow - keptAt < TimeSpan.FromSeconds(1))) return;
        keptVersion = queue.Version;
        keptAt = DateTime.UtcNow;
        var items = queue.Export();
        if (items.Count > 0) keptPath ??= QueueFile.NewAutoSave();
        var path = keptPath;
        void Write()
        {
            if (path == null) return;
            try
            {
                if (items.Count > 0) QueueFile.Save(path, items);
                else File.Delete(path); // an empty queue leaves nothing to bring back
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { BeginInvoke(() => log.Write($"The queue could not be saved: {e.Message}", LogKind.Problem)); }
        }
        if (now)
        {
            keeping.Wait();
            Write();
        }
        else keeping = Task.Run(Write);
    }

    /// <summary>Nothing is saved until the Restore Queue window has been dealt with, so its list stays as it was.</summary>
    bool restoreDecided;

    /// <summary>Opens Restore Queue when a queue was left from an earlier run.</summary>
    void OfferKeptQueue()
    {
        if (QueueFile.List(all: false).Count > 0) OpenRestoreQueue();
        restoreDecided = true;
    }

    void OpenRestoreQueue() => RestoreQueueWindow.Show(this, S, path =>
    {
        var saved = QueueFile.Load(path);
        if (saved.Count == 0) { log.Write($"{Path.GetFileName(path)} has nothing in it that ProTransfer can read", LogKind.Problem); return; }
        PutBack(saved, Path.GetFileName(path));
        // An auto-save that has been loaded lives on in this run's own one, so it is not offered twice.
        if (Path.GetDirectoryName(path) == QueueFile.AutoFolder)
        {
            if (restoreDecided) KeepQueue(now: true);
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    });

    void PutBack(List<SavedItem> saved, string from)
    {
        var missing = queue.Import(saved, id => sites.Find(id) ?? sites.History.Find(h => h.Id == id));
        var back = saved.Count - missing;
        log.Write($"{back} {(back == 1 ? "item" : "items")} put back in the queue from {from}" + (missing > 0 ? $". {missing} left out, because their site is no longer in Site Manager" : ""), missing > 0 ? LogKind.Problem : LogKind.Command);
    }

    void SaveQueueAs()
    {
        var items = queue.Export();
        if (items.Count == 0) { log.Write("The queue is empty, so there is nothing to save", LogKind.Problem); return; }
        Directory.CreateDirectory(QueueFile.Folder);
        using var dialog = new SaveFileDialog { Title = "Save Queue", Filter = "ProTransfer queue (*.ptq)|*.ptq", DefaultExt = "ptq", FileName = "Queue", InitialDirectory = QueueFile.Folder };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            QueueFile.Save(dialog.FileName, items);
            log.Write($"Queue saved: {items.Count} {(items.Count == 1 ? "item" : "items")} to {dialog.FileName}", LogKind.Command);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The queue could not be saved: {e.Message}", LogKind.Problem); }
    }

    void LoadQueueFrom()
    {
        Directory.CreateDirectory(QueueFile.Folder);
        using var dialog = new OpenFileDialog { Title = "Load Queue", Filter = "ProTransfer queue (*.ptq)|*.ptq", InitialDirectory = QueueFile.Folder };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var saved = QueueFile.Load(dialog.FileName);
            if (saved.Count == 0) { log.Write($"{Path.GetFileName(dialog.FileName)} has nothing in it that ProTransfer can read", LogKind.Problem); return; }
            PutBack(saved, Path.GetFileName(dialog.FileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The queue could not be loaded: {e.Message}", LogKind.Problem); }
    }

    void OpenSiteManager()
    {
        using var window = new SiteManager(sites, S);
        window.ShowDialog(this);
        if (window.ToConnect is Site site) ServerPanel.Connect(site);
    }

    /// <summary>The side a new connection goes to: the active one if it shows servers, otherwise the right.</summary>
    FilePanel ServerPanel => active.IsServerSide ? active : right;

    void OpenQuickConnect(FilePanel panel)
    {
        using var window = new QuickConnect(S, sites);
        if (window.ShowDialog(this) == DialogResult.OK) panel.Connect(window.Chosen!);
    }

    void FillConnectMenu(ToolStripItemCollection items, FilePanel panel)
    {
        items.Add(new ToolStripMenuItem("Quick Connect", null, (_, _) => OpenQuickConnect(panel)) { ShortcutKeyDisplayString = "F8" });
        items.Add(new ToolStripSeparator());
        var history = new ToolStripMenuItem("History") { Enabled = sites.History.Count > 0 };
        foreach (var used in sites.History)
            history.DropDownItems.Add(Entry(sites.Find(used.Id) ?? used));
        items.Add(history);
        if (sites.Root.CountSites() + sites.Root.Groups.Count > 0) items.Add(new ToolStripSeparator());
        AddGroup(items, sites.Root);

        void AddGroup(ToolStripItemCollection into, SiteGroup group)
        {
            foreach (var child in group.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var inner = new ToolStripMenuItem(Plain(child.Name)) { Enabled = child.CountSites() > 0 };
                AddGroup(inner.DropDownItems, child);
                into.Add(inner);
            }
            foreach (var site in group.Sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)) into.Add(Entry(site));
        }

        ToolStripMenuItem Entry(Site site) => new(Plain(site.Name), null, (_, _) => panel.Connect(site)) { Enabled = site.Address.Length > 0 };
        static string Plain(string text) => text.Replace("&", "&&"); // otherwise menus underline the next letter
    }

    void HasConnected(FilePanel panel, Site site, LogBox log)
    {
        try { sites.Connected(site); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The history could not be saved: {e.Message}", LogKind.Problem); }
        var other = panel == left ? right : left;
        if (site.LocalPath.Length > 0 && !other.IsServerSide) other.Open(site.LocalPath);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        log.File?.Dispose(); // writes the last lines
        left.Shut();
        right.Shut();
        base.OnFormClosed(e);
    }

    int S(int size) => (int)Math.Round(size * DeviceDpi / 96.0);

    SplitContainer Split(Orientation direction, Control first, Control second)
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = direction,
            SplitterWidth = S(4),
            TabStop = false,
            Margin = Padding.Empty,
        };
        split.Panel1.Controls.Add(first);
        split.Panel2.Controls.Add(second);
        return split;
    }

    static void Match(SplitContainer from, SplitContainer to)
    {
        if (to.SplitterDistance != from.SplitterDistance && from.Width == to.Width) to.SplitterDistance = from.SplitterDistance;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        foreach (var split in new[] { top, bottom })
        {
            split.Panel1MinSize = split.Panel2MinSize = S(250);
            split.SplitterDistance = (split.Width - split.SplitterWidth) / 2;
        }
        rows.Panel1MinSize = S(220);
        rows.Panel2MinSize = S(70);
        rows.SplitterDistance = rows.Height * 3 / 4;

        var start = StartFolder();
        left.Open(start);
        right.ShowSide(server: true); // normally the PC is on the left and a server on the right
        right.SetLocalFolder(start);
    }

    /// <summary>Where the PC side opens, as set in Settings. A folder that has gone falls back to the Desktop.</summary>
    string StartFolder()
    {
        var wanted = settings.Current.StartIn switch
        {
            ProTransfer.StartFolder.LastUsed => settings.Current.LastFolder,
            ProTransfer.StartFolder.Chosen => settings.Current.ChosenFolder,
            _ => "",
        };
        if (wanted.Length > 0 && Directory.Exists(wanted)) return wanted;
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        return Directory.Exists(desktop) ? desktop : Folders.ThisPc;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        left.FocusList();
        BeginInvoke(OfferKeptQueue); // once the window is up
    }

    void Activate(FilePanel panel)
    {
        active = panel;
        left.IsActive = panel == left;
        right.IsActive = panel == right;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Tab && (left.ListHasFocus || right.ListHasFocus))
        {
            (left.ListHasFocus ? right : left).FocusList();
            return true;
        }
        // The menu's keys (Delete, Insert, F2 and the rest) are caught here, before the list itself can use them up.
        if (left.ListHasFocus && left.RunShortcut(keyData) || right.ListHasFocus && right.RunShortcut(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---- when the queue finishes ----

    enum AfterFinish { Nothing, Disconnect, Close, Sleep, ShutDown }
    static readonly (AfterFinish What, string Name)[] AfterChoices =
        [(AfterFinish.Nothing, "Do Nothing"), (AfterFinish.Disconnect, "Disconnect"), (AfterFinish.Close, "Close ProTransfer"), (AfterFinish.Sleep, "Sleep the PC"), (AfterFinish.ShutDown, "Shut Down the PC")];
    AfterFinish afterQueue = AfterFinish.Nothing;
    ToolStripMenuItem? whenFinished;

    ToolStripMenuItem WhenFinishedMenu()
    {
        whenFinished = new ToolStripMenuItem("When the Queue Finishes");
        foreach (var (what, name) in AfterChoices)
        {
            var choice = new ToolStripMenuItem(name) { Checked = what == afterQueue, CheckOnClick = false };
            choice.Click += (_, _) => SetAfterQueue(what);
            whenFinished.DropDownItems.Add(choice);
        }
        return whenFinished;
    }

    void SetAfterQueue(AfterFinish what)
    {
        afterQueue = what;
        for (var i = 0; i < AfterChoices.Length; i++) ((ToolStripMenuItem)whenFinished!.DropDownItems[i]).Checked = AfterChoices[i].What == what;
        if (what != AfterFinish.Nothing) log.Write($"When the queue finishes: {AfterChoices.First(c => c.What == what).Name}", LogKind.Command);
    }

    /// <summary>Does what was chosen. Closing, sleeping and shutting down wait 30 seconds first, and can be stopped.</summary>
    void AfterQueue()
    {
        var what = afterQueue;
        if (what == AfterFinish.Nothing) return;
        if (what == AfterFinish.Disconnect)
        {
            foreach (var panel in new[] { left, right }) if (panel.IsServerSide) panel.Disconnect();
            return;
        }
        var action = what switch { AfterFinish.Close => "close ProTransfer", AfterFinish.Sleep => "put the PC to sleep", _ => "shut down the PC" };
        if (!Countdown.Wait(this, S, $"The queue has finished. ProTransfer will {action} in", 30)) { log.Write($"Stopped: {action}", LogKind.Command); return; }
        SetAfterQueue(AfterFinish.Nothing); // done once, not again on the next queue
        switch (what)
        {
            case AfterFinish.Close: Close(); break;
            case AfterFinish.Sleep: Application.SetSuspendState(PowerState.Suspend, false, false); break;
            case AfterFinish.ShutDown:
                KeepQueue(now: true);
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { log.Write($"The PC could not be shut down: {e.Message}", LogKind.Problem); }
                break;
        }
    }

    // ---- the queue list's right-click menu ----

    ContextMenuStrip MakeQueueMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new FlatRenderer() };
        var start = Item("Transfer Queue", StartQueue, Keys.Control | Keys.Z);
        var openSource = Item("Open Source Folder", () => OpenQueueFolder(source: true));
        var openTarget = Item("Open Target Folder", () => OpenQueueFolder(source: false));
        var openBoth = Item("Open Source and Target Folders", () => { OpenQueueFolder(source: true); OpenQueueFolder(source: false); });
        var advanced = Sub("Advanced", openSource, openTarget, openBoth);
        var delete = Item("Delete", () => { queue.Remove(queueList.Chosen()); queueList.SelectedIndices.Clear(); queueList.UpdateNow(); }, Keys.Delete);
        var move = Sub("Move", Item("To the Top", () => MoveQueue(TransferQueue.Place.Top)), Item("Up", () => MoveQueue(TransferQueue.Place.Up)),
            Item("Down", () => MoveQueue(TransferQueue.Place.Down)), Item("To the Bottom", () => MoveQueue(TransferQueue.Place.Bottom)));
        var clearFailed = Item("Clear All Failed", () => { queue.Remove(queue.FailedPlaces()); queueList.SelectedIndices.Clear(); queueList.UpdateNow(); });
        var retrySelected = Item("Retry Selected", () => RetryFailed(queueList.Chosen()), Keys.Control | Keys.R);
        var retryAll = Item("Retry All Failed", () => RetryFailed(queue.FailedPlaces()), Keys.Control | Keys.Alt | Keys.R);
        var failed = Sub("Failed", retrySelected, retryAll, new ToolStripSeparator(), clearFailed);
        var clear = Item("Clear", ClearQueue);
        menu.Items.AddRange([start, new ToolStripSeparator(), advanced, new ToolStripSeparator(), delete, move, failed, new ToolStripSeparator(),
            Item("Restore...", OpenRestoreQueue, Keys.F11), Item("Load...", LoadQueueFrom, Keys.Control | Keys.L), Item("Save As...", SaveQueueAs, Keys.Control | Keys.S),
            new ToolStripSeparator(), clear]);
        void Refresh()
        {
            var chosen = queueList.Chosen().Count > 0;
            start.Enabled = queue.Count > 0 && !queue.IsRunning;
            advanced.Enabled = openSource.Enabled = openTarget.Enabled = openBoth.Enabled = queueList.Chosen().Count == 1;
            delete.Enabled = move.Enabled = chosen;
            failed.Enabled = clearFailed.Enabled = retryAll.Enabled = queue.FailedPlaces().Count > 0;
            retrySelected.Enabled = queueList.Chosen().Any(p => queue.At(p)?.State == ItemState.Failed);
            clear.Enabled = queue.Count > 0;
        }
        menu.Opening += (_, _) => Refresh();
        queueList.BeforeShortcut = Refresh;
        return menu;

        static ToolStripMenuItem Item(string name, Action click, Keys keys = Keys.None)
        {
            var item = new ToolStripMenuItem(name) { ShortcutKeys = keys };
            if (keys == Keys.Delete) item.ShortcutKeyDisplayString = "Del";
            item.Click += (_, _) => click();
            return item;
        }
        static ToolStripMenuItem Sub(string name, params ToolStripItem[] items) => new(name, null, items);
    }

    void RetryFailed(IReadOnlyCollection<int> places)
    {
        if (queue.Retry(places) == 0) return;
        queueList.UpdateNow();
        if (!queue.IsRunning) _ = queue.Start(retryFailed: false); // only these, not every failed file
    }

    void MoveQueue(TransferQueue.Place where)
    {
        var now = queue.Move(queueList.Chosen(), where);
        queueList.UpdateNow();
        queueList.Choose(now);
    }

    void ClearQueue()
    {
        if (settings.Current.AskClearQueue && Ask.Show(this, "Take everything out of the queue?", "Clear", MessageBoxButtons.YesNo, MessageBoxIcon.None, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
        queue.Remove([.. Enumerable.Range(0, queue.Count)]);
        queueList.SelectedIndices.Clear();
        queueList.UpdateNow();
    }

    /// <summary>Shows the folder a queued file comes from or goes to, logging in to its server when needed.</summary>
    void OpenQueueFolder(bool source)
    {
        if (queueList.Chosen() is not [var place] || queue.At(place) is not QueueItem item) return;
        var onServer = item.Upload != source;
        var path = item.IsFolder ? (onServer ? item.RemotePath : item.LocalPath)
            : onServer ? ServerPath.Split(item.RemotePath).Folder : Path.GetDirectoryName(item.LocalPath)!;
        if (!onServer)
        {
            var local = !left.IsServerSide ? left : right;
            local.SetLocalFolder(path);
            return;
        }
        var server = new[] { left, right }.FirstOrDefault(p => p.IsServerSide && p.Session?.Site.Id == item.Site.Id);
        if (server != null) server.Open(path);
        else ServerPanel.Connect(sites.Find(item.Site.Id) ?? item.Site, path);
    }

    /// <summary>Starts or stops saving the log to disk, as Settings says.</summary>
    void UseLogFile()
    {
        if (settings.Current.SaveLog && log.File == null) log.File = new LogFile();
        else if (!settings.Current.SaveLog && log.File != null)
        {
            log.File.Dispose();
            log.File = null;
        }
    }

    /// <summary>Notes the PC folder on show, for "the folder it was last in".</summary>
    void RememberFolder()
    {
        if ((!left.IsServerSide ? left : right).Folder is not string folder || folder == settings.Current.LastFolder) return;
        try { settings.Save(settings.Current with { LastFolder = folder }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- backing up and restoring ----

    void BackUpSettings()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Back Up Sites and Settings",
            Filter = "ProTransfer backup (*.ptbackup)|*.ptbackup",
            FileName = $"ProTransfer {DateTime.Now:yyyy-MM-dd}.ptbackup",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (BackupPasswordWindow.Ask(this, S, twice: true) is not string password) return;
        try
        {
            var (root, history) = sites.ForBackup();
            SettingsBackup.Write(dialog.FileName, password, root, history, settings.Current);
            log.Write($"Backed up {sites.Root.CountSites()} sites, their passwords and the settings to {dialog.FileName}, locked with your backup password", LogKind.Command);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The backup could not be saved: {e.Message}", LogKind.Problem); }
    }

    void RestoreSettings()
    {
        using var dialog = new OpenFileDialog { Title = "Restore Sites and Settings", Filter = "ProTransfer backup (*.ptbackup)|*.ptbackup", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        (SiteGroup Root, List<Site> History, AppSettings Settings) backup;
        while (true)
        {
            if (BackupPasswordWindow.Ask(this, S, twice: false) is not string password) return;
            try { backup = SettingsBackup.Read(dialog.FileName, password); break; }
            catch (InvalidDataException e) when (e.Message.StartsWith("The backup password is wrong")) { log.Write(e.Message, LogKind.Problem); } // ask again
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { log.Write($"{Path.GetFileName(dialog.FileName)} could not be restored: {e.Message}", LogKind.Problem); return; }
        }
        if (Ask.Show(this, $"Replace your site list, Quick Connect history and settings with the {backup.Root.CountSites()} sites and settings in this backup?",
            "Restore", MessageBoxButtons.YesNo, MessageBoxIcon.None, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
        try
        {
            sites.Restore(backup.Root, backup.History);
            settings.Save(backup.Settings);
            queue.Settings = settings.Current;
            Speed.Percent = settings.Current.SpeedPercent;
            UseLogFile();
            log.Write($"Restored {backup.Root.CountSites()} sites, their passwords and the settings from {Path.GetFileName(dialog.FileName)}", LogKind.Command);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The backup could not be restored: {e.Message}", LogKind.Problem); }
    }

    void OpenSettings()
    {
        using var window = new SettingsWindow(S, settings.Current);
        if (window.ShowDialog(this) != DialogResult.OK || window.Result == settings.Current) return;
        try { settings.Save(window.Result); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The settings could not be saved: {e.Message}", LogKind.Problem); return; }
        queue.Settings = settings.Current;
        UseLogFile();
        Theme.Use(settings.Current.Look);
    }

    MenuStrip MakeMenu()
    {
        var menu = new MenuStrip { Renderer = new FlatRenderer(), Padding = new Padding(0, S(2), 0, S(2)) };
        Add("Session", Item("Quick Connect", () => OpenQuickConnect(ServerPanel), Keys.F8), Item("Disconnect", () => ServerPanel.Disconnect()), new ToolStripSeparator(), Item("Exit", Close));
        Add("Sites", Item("Site Manager", OpenSiteManager));
        Add("Options", Item("Settings...", OpenSettings, Keys.F6), new ToolStripSeparator(), Item("Back Up Sites and Settings...", BackUpSettings), Item("Restore Sites and Settings...", RestoreSettings));
        Add("Queue", Item("Start", StartQueue), Item("Pause", PauseQueue), new ToolStripSeparator(), WhenFinishedMenu(), new ToolStripSeparator(),
            Item("Save Queue...", SaveQueueAs), Item("Load Queue...", LoadQueueFrom), Item("Restore Queue...", OpenRestoreQueue));
        Add("Directory", Item("Parent Directory", () => active.GoUp()), Item("Refresh", () => active.Reload(), Keys.F5));
        Add("Help", Item("ProTransfer Help", () => HelpWindow.Open(this, S), Keys.F1));
        var about = new ToolStripMenuItem("About");
        about.Click += (_, _) => AboutWindow.Show(this, S);
        menu.Items.Add(about);
        return menu;

        void Add(string name, params ToolStripItem[] items) => menu.Items.Add(new ToolStripMenuItem(name, null, items));

        // An item with nothing behind it yet is greyed out.
        static ToolStripMenuItem Item(string name, Action? click = null, Keys keys = Keys.None)
        {
            var item = new ToolStripMenuItem(name) { Enabled = click != null, ShortcutKeys = keys };
            if (click != null) item.Click += (_, _) => click();
            return item;
        }
    }
}
