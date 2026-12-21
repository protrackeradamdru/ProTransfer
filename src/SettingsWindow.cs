namespace ProTransfer;

/// <summary>The program's Settings window: a list of pages on the left, the chosen page on the right.</summary>
sealed class SettingsWindow : Form
{
    readonly Func<int, int> S;
    readonly ListBox pages = new() { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, DrawMode = DrawMode.OwnerDrawFixed };
    readonly Panel holder = new();
    readonly List<(string Name, Panel Page)> all = [];

    // Transfers
    readonly NumericUpDown retryUploads = Number(0, 99), retryDownloads = Number(0, 99), stallSeconds = Number(5, 3600);
    readonly TrackBar speed = new() { Minimum = 1, Maximum = 10, LargeChange = 1, SmallChange = 1, TickFrequency = 1, AutoSize = false };
    readonly Label speedShown = new() { AutoSize = true };
    readonly int speedBefore = Speed.Percent;
    readonly CheckBox restartStalled = new() { Text = "Start a transfer again when no data has moved for", AutoSize = true };

    // Confirmations
    readonly CheckBox askDelete = Tick("Deleting files and folders"), askClear = Tick("Clearing the queue"),
        askClose = Tick("Closing ProTransfer while files are being sent"), askDeleteSite = Tick("Deleting a site in Site Manager"),
        askSave = Tick("Leaving a site in Site Manager with unsaved changes");

    // Folders
    readonly RadioButton startDesktop = new() { Text = "The Desktop", AutoSize = true }, startLast = new() { Text = "The folder it was last in", AutoSize = true },
        startChosen = new() { Text = "This folder:", AutoSize = true };
    readonly TextBox chosenFolder = new();
    readonly Button browse = new() { Text = "Browse..." };
    readonly CheckBox checkSpace = Tick("Check there is enough free space before each download");

    // Log
    readonly CheckBox saveLog = Tick("Save the log to a file, one file a day, kept for 7 days");

    // Skip list
    readonly TextBox skipName = new();
    Button? okButton;
    readonly ListBox skipNames = new() { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, Sorted = true };

    // Look
    readonly RadioButton lookWindows = new() { Text = "Same as Windows", AutoSize = true }, lookLight = new() { Text = "Light", AutoSize = true },
        lookDark = new() { Text = "Dark", AutoSize = true };

    public AppSettings Result { get; private set; }

    public SettingsWindow(Func<int, int> scale, AppSettings now)
    {
        S = scale;
        Result = now;
        Text = "Settings";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(S(620), S(400));

        pages.ItemHeight = S(22);
        pages.Bounds = new Rectangle(S(10), S(10), S(150), S(340));
        holder.Bounds = new Rectangle(S(172), S(10), S(438), S(340));
        var accept = okButton = new Button { Text = "OK", Bounds = new Rectangle(S(430), S(362), S(85), S(27)), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(S(525), S(362), S(85), S(27)), DialogResult = DialogResult.Cancel };
        Controls.AddRange([pages, holder, accept, cancel]);
        AcceptButton = accept;
        CancelButton = cancel;

        AddPage("Look", LookPage(now));
        AddPage("Transfers", TransfersPage(now));
        AddPage("Confirmations", ConfirmationsPage(now));
        AddPage("Folders", FoldersPage(now));
        AddPage("Log", LogPage(now));
        AddPage("Skip List", SkipPage(now));

        pages.SelectedIndexChanged += (_, _) => { Show(pages.SelectedIndex); pages.Invalidate(); };
        pages.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var chosen = e.Index == pages.SelectedIndex;
            using (var back = new SolidBrush(chosen ? Theme.Hover : Theme.Field)) e.Graphics.FillRectangle(back, e.Bounds);
            if (chosen) using (var mark = new SolidBrush(Theme.Blue)) e.Graphics.FillRectangle(mark, e.Bounds.Left, e.Bounds.Top, 3, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, pages.Items[e.Index].ToString(), Font, new Rectangle(e.Bounds.Left + 10, e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        pages.SelectedIndex = 0;
        accept.Click += (_, _) => Result = Read(now);
        FormClosed += (_, _) => { if (DialogResult != DialogResult.OK) Speed.Percent = speedBefore; }; // Cancel puts the speed back
        Theme.Dress(this);
    }

    void AddPage(string name, Panel page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        holder.Controls.Add(page);
        all.Add((name, page));
        pages.Items.Add(name);
    }

    void Show(int index)
    {
        for (var i = 0; i < all.Count; i++) all[i].Page.Visible = i == index;
    }

    Panel TransfersPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "When a file fails", ref y);
        Row(page, "Try a failed upload again", retryUploads, "more times", ref y);
        Row(page, "Try a failed download again", retryDownloads, "more times", ref y);
        y += S(12);
        Heading(page, "When a transfer gets stuck", ref y);
        restartStalled.Location = new Point(S(4), y + S(3));
        stallSeconds.Bounds = new Rectangle(restartStalled.Left + S(300), y, S(60), S(23));
        page.Controls.AddRange([restartStalled, stallSeconds, new Label { Text = "seconds", AutoSize = true, Location = new Point(stallSeconds.Right + S(6), y + S(3)) }]);
        restartStalled.CheckedChanged += (_, _) => stallSeconds.Enabled = restartStalled.Checked;

        retryUploads.Value = Math.Clamp(now.RetryUploads, 0, 99);
        retryDownloads.Value = Math.Clamp(now.RetryDownloads, 0, 99);
        restartStalled.Checked = now.StallSeconds > 0;
        stallSeconds.Value = now.StallSeconds > 0 ? Math.Clamp(now.StallSeconds, 5, 3600) : 60;
        stallSeconds.Enabled = restartStalled.Checked;

        y += S(44);
        Heading(page, "Speed limit", ref y);
        speed.Bounds = new Rectangle(S(4), y, S(300), S(34));
        speedShown.Location = new Point(speed.Right + S(10), y + S(6));
        page.Controls.AddRange([speed, speedShown]);
        y += S(40);
        page.Controls.Add(new Label { Text = "A share of the top speed ProTransfer measures when a queue starts.", AutoSize = true, Location = new Point(S(4), y) });
        speed.Value = Math.Clamp(now.SpeedPercent / 10, 1, 10);
        void ShowSpeed()
        {
            var percent = speed.Value * 10;
            speedShown.Text = percent >= 100 ? "100% (no limit)" : $"{percent}%";
            Speed.Percent = percent; // takes effect straight away, even during a transfer
        }
        speed.ValueChanged += (_, _) => ShowSpeed();
        ShowSpeed();
        return page;
    }

    Panel FoldersPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Your PC side opens in", ref y);
        foreach (var radio in new[] { startDesktop, startLast, startChosen })
        {
            radio.Location = new Point(S(4), y);
            page.Controls.Add(radio);
            y += S(28);
        }
        chosenFolder.Bounds = new Rectangle(S(24), y, S(320), S(23));
        browse.Bounds = new Rectangle(chosenFolder.Right + S(6), y - S(1), S(82), S(25));
        page.Controls.AddRange([chosenFolder, browse]);
        y += S(40);
        Heading(page, "Downloads", ref y);
        checkSpace.Location = new Point(S(4), y);
        page.Controls.Add(checkSpace);

        (now.StartIn switch { StartFolder.LastUsed => startLast, StartFolder.Chosen => startChosen, _ => startDesktop }).Checked = true;
        chosenFolder.Text = now.ChosenFolder;
        checkSpace.Checked = now.CheckFreeSpace;
        void Enable() => chosenFolder.Enabled = browse.Enabled = startChosen.Checked;
        startChosen.CheckedChanged += (_, _) => Enable();
        Enable();
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = Directory.Exists(chosenFolder.Text) ? chosenFolder.Text : "", UseDescriptionForTitle = true, Description = "Your PC side opens in" };
            if (picker.ShowDialog(this) == DialogResult.OK) chosenFolder.Text = picker.SelectedPath;
        };
        return page;
    }

    Panel LookPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Colours", ref y);
        foreach (var radio in new[] { lookWindows, lookLight, lookDark })
        {
            radio.Location = new Point(S(4), y);
            page.Controls.Add(radio);
            y += S(28);
        }
        (now.Look switch { Look.Light => lookLight, Look.Dark => lookDark, _ => lookWindows }).Checked = true;
        return page;
    }

    Panel LogPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Log", ref y);
        saveLog.Location = new Point(S(4), y);
        saveLog.Checked = now.SaveLog;
        y += S(34);
        var open = new Button { Text = "Open the Log Folder", Bounds = new Rectangle(S(4), y, S(150), S(27)) };
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(LogFile.Folder);
            Shell.Open(LogFile.Folder);
        };
        page.Controls.AddRange([saveLog, open]);
        return page;
    }

    Panel SkipPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Never send or fetch these files and folders", ref y);
        var note = new Label
        {
            Text = "* means any letters. ? means one letter.\nCapital letters count: add Sample and sample to skip both.",
            AutoSize = false, Bounds = new Rectangle(S(4), y, S(430), S(36)),
        };
        y += S(42);
        skipName.Bounds = new Rectangle(S(4), y, S(300), S(23));
        var add = new Button { Text = "Add", Bounds = new Rectangle(S(314), y - S(1), S(85), S(27)) };
        y += S(34);
        skipNames.Bounds = new Rectangle(S(4), y, S(300), S(340) - y);
        var remove = new Button { Text = "Remove", Bounds = new Rectangle(S(314), y, S(85), S(27)) };
        page.Controls.AddRange([note, skipName, add, skipNames, remove]);
        foreach (var name in now.SkipList) skipNames.Items.Add(name);

        void Add()
        {
            var name = skipName.Text.Trim();
            if (name.Length > 0 && !skipNames.Items.Cast<string>().Contains(name, StringComparer.Ordinal)) skipNames.Items.Add(name);
            skipName.Clear();
            skipName.Focus();
        }
        add.Click += (_, _) => Add();
        // While typing a name, Enter adds it instead of closing the window.
        skipName.Enter += (_, _) => AcceptButton = add;
        skipName.Leave += (_, _) => AcceptButton = okButton;
        remove.Click += (_, _) => { foreach (var name in skipNames.SelectedItems.Cast<string>().ToList()) skipNames.Items.Remove(name); };
        skipNames.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) remove.PerformClick(); };
        remove.Enabled = false;
        skipNames.SelectedIndexChanged += (_, _) => remove.Enabled = skipNames.SelectedIndex >= 0;
        return page;
    }

    Panel ConfirmationsPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Ask first before", ref y);
        foreach (var (box, on) in new[] { (askDelete, now.AskDelete), (askClear, now.AskClearQueue), (askClose, now.AskCloseWhileTransferring), (askDeleteSite, now.AskDeleteSite), (askSave, now.AskSaveSiteChanges) })
        {
            box.Checked = on;
            box.Location = new Point(S(4), y);
            page.Controls.Add(box);
            y += S(28);
        }
        return page;
    }

    AppSettings Read(AppSettings now) => now with
    {
        AskDelete = askDelete.Checked,
        AskClearQueue = askClear.Checked,
        AskCloseWhileTransferring = askClose.Checked,
        AskDeleteSite = askDeleteSite.Checked,
        AskSaveSiteChanges = askSave.Checked,
        StartIn = startChosen.Checked && chosenFolder.Text.Trim().Length > 0 ? StartFolder.Chosen : startLast.Checked ? StartFolder.LastUsed : StartFolder.Desktop,
        ChosenFolder = chosenFolder.Text.Trim(),
        CheckFreeSpace = checkSpace.Checked,
        SaveLog = saveLog.Checked,
        SkipList = [.. skipNames.Items.Cast<string>()],
        SpeedPercent = speed.Value * 10,
        Look = lookLight.Checked ? Look.Light : lookDark.Checked ? Look.Dark : Look.Windows,
        RetryUploads = (int)retryUploads.Value,
        RetryDownloads = (int)retryDownloads.Value,
        StallSeconds = restartStalled.Checked ? (int)stallSeconds.Value : 0,
    };

    // ---- layout helpers ----

    void Heading(Panel page, string text, ref int y)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Tag = "heading", Location = new Point(0, y) });
        y += S(26);
    }

    void Row(Panel page, string text, Control box, string after, ref int y)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(S(4), y + S(3)) });
        box.Bounds = new Rectangle(S(200), y, S(60), S(23));
        page.Controls.Add(box);
        page.Controls.Add(new Label { Text = after, AutoSize = true, Location = new Point(box.Right + S(6), y + S(3)) });
        y += S(30);
    }

    static CheckBox Tick(string text) => new() { Text = text, AutoSize = true };

    static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, TextAlign = HorizontalAlignment.Right };
}
