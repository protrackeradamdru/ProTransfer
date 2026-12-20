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
