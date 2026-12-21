namespace ProTransfer;

/// <summary>Asks for one line of text.</summary>
static class TextWindow
{
    public static string? Ask(Control owner, Func<int, int> scale, string title, string label, string text, string button)
    {
        using var window = new Form
        {
            Text = title,
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(scale(440), scale(112)),
        };
        var box = new TextBox { Text = text, Bounds = new Rectangle(scale(12), scale(34), scale(416), scale(24)), AccessibleName = label };
        var accept = new Button { Text = button, Bounds = new Rectangle(scale(248), scale(72), scale(85), scale(27)), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(scale(343), scale(72), scale(85), scale(27)), DialogResult = DialogResult.Cancel };
        window.Controls.AddRange([new Label { Text = label, Bounds = new Rectangle(scale(10), scale(12), scale(416), scale(20)), UseMnemonic = false, AutoEllipsis = true }, box, accept, cancel]);
        window.AcceptButton = accept;
        window.CancelButton = cancel;
        box.TextChanged += (_, _) => accept.Enabled = box.Text.Trim().Length > 0;
        accept.Enabled = text.Length > 0;
        window.Shown += (_, _) => box.SelectAll();
        return window.ShowDialog(owner.FindForm()) == DialogResult.OK ? box.Text.Trim() : null;
    }
}

/// <summary>Shows what the server says about a file, and lets its permissions be changed.</summary>
static class ServerProperties
{
    /// <returns>The new permissions, for example 755, or null when nothing is to change.</returns>
    public static string? Ask(Control owner, Func<int, int> scale, Entry entry)
    {
        using var window = new Form
        {
            Text = "Properties",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(scale(440), scale(262)),
        };
        var lines = new[] { ("Name:", entry.Name), ("Folder:", ServerPath.Split(entry.FullPath).Folder), ("Size:", entry.IsFolder ? "" : $"{Display.Size(entry.Size)} ({entry.Size:N0} bytes)"), ("Date:", Display.Date(entry.Modified)) };
        for (var i = 0; i < lines.Length; i++)
        {
            window.Controls.Add(new Label { Text = lines[i].Item1, Bounds = new Rectangle(scale(10), scale(12 + i * 24), scale(90), scale(20)) });
            window.Controls.Add(new Label { Text = lines[i].Item2, Bounds = new Rectangle(scale(100), scale(12 + i * 24), scale(330), scale(20)), UseMnemonic = false, AutoEllipsis = true });
        }

        var known = entry.Attributes.Length >= 10;
        var before = known ? entry.Attributes[1..10] : "---------";
        var ticks = new CheckBox[9];
        string[] who = ["Owner", "Group", "Everyone"], what = ["Read", "Write", "Run / open"];
        for (var row = 0; row < 3; row++)
        {
            window.Controls.Add(new Label { Text = who[row] + ":", Bounds = new Rectangle(scale(10), scale(122 + row * 26), scale(90), scale(20)) });
            for (var column = 0; column < 3; column++)
                window.Controls.Add(ticks[row * 3 + column] = new CheckBox
                {
                    Text = what[column], Checked = before[row * 3 + column] is not ('-' or 'S' or 'T'), Enabled = known,
                    Bounds = new Rectangle(scale(100 + column * 100), scale(120 + row * 26), scale(98), scale(22)), AccessibleName = $"{who[row]} {what[column]}",
                });
        }
        string Mode() => string.Concat(Enumerable.Range(0, 3).Select(r => (ticks[r * 3].Checked ? 4 : 0) + (ticks[r * 3 + 1].Checked ? 2 : 0) + (ticks[r * 3 + 2].Checked ? 1 : 0)));
        var start = Mode();
        var accept = new Button { Text = "OK", Bounds = new Rectangle(scale(248), scale(222), scale(85), scale(27)), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(scale(343), scale(222), scale(85), scale(27)), DialogResult = DialogResult.Cancel };
        window.Controls.AddRange([accept, cancel]);
        window.AcceptButton = accept;
        window.CancelButton = cancel;
        return window.ShowDialog(owner.FindForm()) == DialogResult.OK && Mode() != start ? Mode() : null;
    }
}

/// <summary>Lists saved queues, shows what is in the chosen one, and loads it into the queue.</summary>
static class RestoreQueueWindow
{
    public static void Show(Form owner, Func<int, int> scale, Action<string> load)
    {
        using var window = new Form
        {
            Text = "Restore Queue",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(scale(600), scale(300)),
            MinimumSize = new Size(scale(500), scale(260)),
        };
        int S(int n) => scale(n);
        Label Heading(string text) => new() { Text = text, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 9, FontStyle.Bold), BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(220, 230, 242) };
        var listHead = Heading("Queue List");
        var previewHead = Heading("Preview");
        var queues = new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        var display = new Label { Text = "Display:", AutoSize = true };
        var autoOnly = new RadioButton { Text = "Auto-saves", Checked = true, AutoSize = true };
        var all = new RadioButton { Text = "All", AutoSize = true };
        var preview = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle, ShowItemToolTips = true };
        preview.Columns.Add("Name", S(900));
        preview.SmallImageList = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(S(16), S(18)) };
        preview.SmallImageList.Images.Add(Pictures.QueueArrow(S(16), S(18), up: true));
        preview.SmallImageList.Images.Add(Pictures.QueueArrow(S(16), S(18), up: false));
        Button Make(string text) => new() { Text = text, Size = new Size(S(78), S(26)) };
        var loadButton = Make("Load");
        var delete = Make("Delete");
        var deleteAll = Make("Delete All");
        var close = Make("Close");
        close.DialogResult = DialogResult.Cancel;
        window.CancelButton = close;
        window.AcceptButton = loadButton;
        window.Controls.AddRange([listHead, previewHead, queues, display, autoOnly, all, preview, loadButton, delete, deleteAll, close]);

        void Place()
        {
            var (w, h) = (window.ClientSize.Width, window.ClientSize.Height);
            var left = S(240);
            var bottom = h - S(44);
            listHead.Bounds = new Rectangle(S(10), S(10), left, S(22));
            queues.Bounds = new Rectangle(S(10), S(31), left, bottom - S(31) - S(30));
            display.Location = new Point(S(14), bottom - S(24));
            autoOnly.Location = new Point(S(70), bottom - S(26));
            all.Location = new Point(S(168), bottom - S(26));
            previewHead.Bounds = new Rectangle(left + S(20), S(10), w - left - S(30), S(22));
            preview.Bounds = new Rectangle(left + S(20), S(31), w - left - S(30), bottom - S(31));
            var y = h - S(36);
            loadButton.Location = new Point(S(10), y);
            delete.Location = new Point(S(96), y);
            deleteAll.Location = new Point(S(182), y);
            close.Location = new Point(w - S(88), y);
        }
        window.Resize += (_, _) => Place();
        Place();

        var paths = new List<string>();
        void Fill()
        {
            paths = QueueFile.List(all.Checked);
            queues.BeginUpdate();
            queues.Items.Clear();
            foreach (var path in paths) queues.Items.Add(Path.GetFileName(path));
            queues.EndUpdate();
            if (paths.Count > 0) queues.SelectedIndex = 0;
            else ShowPreview();
            loadButton.Enabled = delete.Enabled = deleteAll.Enabled = paths.Count > 0;
        }
        void ShowPreview()
        {
            preview.BeginUpdate();
            preview.Items.Clear();
            if (queues.SelectedIndex >= 0)
                foreach (var item in QueueFile.Load(paths[queues.SelectedIndex]).Take(5000))
                {
                    var from = item.Upload ? item.LocalPath : item.RemotePath;
                    preview.Items.Add(new ListViewItem(from, item.Upload ? 0 : 1) { ToolTipText = from });
                }
            preview.EndUpdate();
        }
        queues.SelectedIndexChanged += (_, _) => ShowPreview();
        all.CheckedChanged += (_, _) => Fill();
        queues.DoubleClick += (_, _) => loadButton.PerformClick();
        loadButton.Click += (_, _) =>
        {
            if (queues.SelectedIndex < 0) return;
            load(paths[queues.SelectedIndex]);
            window.Close();
        };
        // Deleted queues go to the Recycle Bin, so one deleted by mistake can be got back.
        delete.Click += (_, _) => { if (queues.SelectedIndex >= 0 && Shell.Recycle(window, [paths[queues.SelectedIndex]])) Fill(); };
        deleteAll.Click += (_, _) => { if (paths.Count > 0 && Shell.Recycle(window, paths)) Fill(); };

        Fill();
        window.ShowDialog(owner);
    }
}

/// <summary>Counts down before something big happens, with a button to stop it.</summary>
static class Countdown
{
    /// <returns>True when the time ran out, false when it was stopped.</returns>
    public static bool Wait(Control owner, Func<int, int> scale, string text, int seconds)
    {
        using var window = new Form
        {
            Text = "ProTransfer",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = true,
            TopMost = true,
            ClientSize = new Size(scale(400), scale(100)),
        };
        var left = seconds;
        var label = new Label { Bounds = new Rectangle(scale(12), scale(14), scale(376), scale(40)), UseMnemonic = false };
        var stop = new Button { Text = "Stop", Bounds = new Rectangle(scale(303), scale(62), scale(85), scale(27)), DialogResult = DialogResult.Cancel };
        void Show() => label.Text = $"{text} {ServerException.Seconds(left)}.";
        Show();
        window.Controls.AddRange([label, stop]);
        window.CancelButton = stop;
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) =>
        {
            if (--left <= 0) { timer.Stop(); window.DialogResult = DialogResult.OK; }
            else Show();
        };
        timer.Start();
        return window.ShowDialog(owner.FindForm()) == DialogResult.OK;
    }
}

/// <summary>Select by Pattern: picks matching files, then offers Transfer and Add to Queue for them.</summary>
static class PatternWindow
{
    /// <returns>True for Transfer, false for Add to Queue, null for Close.</returns>
    public static bool? Show(Control owner, Func<int, int> scale, string pattern, bool canSend, Func<string, List<Entry>> select)
    {
        using var window = new Form
        {
            Text = "Select by Pattern",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(scale(470), scale(150)),
        };
        var label = new Label { Text = "Names to match, such as *.mp3 or *.flac;*.mp3", AutoSize = true, Location = new Point(scale(12), scale(14)) };
        var box = new TextBox { Text = pattern, Bounds = new Rectangle(scale(12), scale(36), scale(360), scale(23)) };
        var pick = new Button { Text = "Select", Bounds = new Rectangle(scale(378), scale(35), scale(80), scale(25)) };
        var picked = new Label { AutoSize = true, Location = new Point(scale(12), scale(72)), Font = new Font("Segoe UI", 9, FontStyle.Bold) };
        var transfer = new Button { Text = "Transfer", Bounds = new Rectangle(scale(158), scale(110), scale(96), scale(27)), DialogResult = DialogResult.Yes, Enabled = false };
        var queue = new Button { Text = "Add to Queue", Bounds = new Rectangle(scale(260), scale(110), scale(96), scale(27)), DialogResult = DialogResult.No, Enabled = false };
        var close = new Button { Text = "Close", Bounds = new Rectangle(scale(362), scale(110), scale(96), scale(27)), DialogResult = DialogResult.Cancel };
        window.Controls.AddRange([label, box, pick, picked, transfer, queue, close]);
        window.AcceptButton = pick;
        window.CancelButton = close;
        pick.Click += (_, _) =>
        {
            if (box.Text.Trim().Length == 0) return;
            var now = select(box.Text.Trim());
            var files = now.Count(e => !e.IsFolder);
            var folders = now.Count - files;
            var parts = new List<string>();
            if (files > 0) parts.Add($"{files} {(files == 1 ? "file" : "files")}, {Display.Size(now.Where(e => !e.IsFolder).Sum(e => e.Size))}");
            if (folders > 0) parts.Add($"{folders} {(folders == 1 ? "folder" : "folders")}");
            picked.Text = now.Count == 0 ? "Nothing selected" : "Selected: " + string.Join(" and ", parts);
            transfer.Enabled = queue.Enabled = canSend && now.Count > 0;
            if (transfer.Enabled)
            {
                window.AcceptButton = transfer; // Enter again sends them
                transfer.Focus();
            }
        };
        box.TextChanged += (_, _) => window.AcceptButton = pick;
        return window.ShowDialog(owner.FindForm()) switch { DialogResult.Yes => true, DialogResult.No => false, _ => null };
    }
}

/// <summary>Asks for the password that locks or unlocks a backup file. When making one it is typed twice.</summary>
static class BackupPasswordWindow
{
    public static string? Ask(Control owner, Func<int, int> scale, bool twice)
    {
        using var window = new Form
        {
            Text = twice ? "Lock the Backup" : "Unlock the Backup",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(scale(380), scale(twice ? 184 : 129)),
        };
        var y = scale(14);
        var intro = new Label
        {
            Text = twice ? "Choose a backup password, at least 8 letters long. You need it to restore." : "Type the backup password.",
            Bounds = new Rectangle(scale(12), y, scale(356), scale(36)),
        };
        y += scale(40);
        var first = new TextBox { UseSystemPasswordChar = true, Bounds = new Rectangle(scale(12), y, scale(356), scale(23)) };
        y += scale(32);
        var again = new TextBox { UseSystemPasswordChar = true, Bounds = new Rectangle(scale(12), y + scale(20), scale(356), scale(23)), Visible = twice };
        var againLabel = new Label { Text = "Type it again", Bounds = new Rectangle(scale(12), y, scale(356), scale(18)), Visible = twice };
        var ok = new Button { Text = "OK", Bounds = new Rectangle(scale(188), window.ClientSize.Height - scale(38), scale(85), scale(27)), DialogResult = DialogResult.OK, Enabled = false };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(scale(283), window.ClientSize.Height - scale(38), scale(85), scale(27)), DialogResult = DialogResult.Cancel };
        void Check() => ok.Enabled = twice ? first.Text.Length >= 8 && first.Text == again.Text : first.Text.Length > 0;
        first.TextChanged += (_, _) => Check();
        again.TextChanged += (_, _) => Check();
        window.Controls.AddRange([intro, first, againLabel, again, ok, cancel]);
        window.AcceptButton = ok;
        window.CancelButton = cancel;
        return window.ShowDialog(owner.FindForm()) == DialogResult.OK ? first.Text : null;
    }
}
