using System.Drawing;
using System.Windows.Forms;

namespace ProTransfer;

/// <summary>F1: short help pages, with the keyboard shortcuts first so they can be seen at a glance.</summary>
sealed class HelpWindow : Form
{
    readonly Func<int, int> S;
    readonly ListBox pages = new() { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, DrawMode = DrawMode.OwnerDrawFixed };
    readonly Panel holder = new();
    readonly List<Panel> all = [];

    public static void Open(Form owner, Func<int, int> scale)
    {
        using var window = new HelpWindow(scale);
        window.ShowDialog(owner);
    }

    HelpWindow(Func<int, int> scale)
    {
        S = scale;
        Text = "ProTransfer Help";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(S(780), S(500));

        pages.ItemHeight = S(22);
        pages.Bounds = new Rectangle(S(10), S(10), S(160), S(440));
        holder.Bounds = new Rectangle(S(184), S(10), S(586), S(440));
        var close = new Button { Text = "Close", Bounds = new Rectangle(S(685), S(462), S(85), S(27)), DialogResult = DialogResult.Cancel };
        Controls.AddRange([pages, holder, close]);
        CancelButton = close;

        AddPage("Shortcuts", ShortcutsPage());
        AddPage("Getting Started", TextPage(
            ("Connect to a server", null),
            ("1.", "Open Sites > Site Manager and add your server."),
            ("2.", "Press Connect. Your PC is on one side and the server on the other."),
            ("3.", "Right-click files and choose Transfer, or Queue to send them later."),
            ("", ""),
            ("Without saving a site", null),
            ("F8", "Quick Connect connects straight away. Past connections are kept in its history.")));
        AddPage("Site Manager", TextPage(
            ("Each site keeps", null),
            ("•", "Its address, login, connection type and number of threads."),
            ("•", "Its starting folders on your PC and on the server."),
            ("", ""),
            ("Safety", null),
            ("•", "Passwords are encrypted and kept on this PC only."),
            ("•", "The first time you connect, ProTransfer asks if you trust the server. It remembers your answer for that site.")));
        AddPage("Transfers and Queue", TextPage(
            ("The queue", null),
            ("•", "Files are sent from the top down."),
            ("•", "Failed files turn red. Right-click > Failed to try them again."),
            ("•", "The queue saves itself. If ProTransfer closes, it offers to restore the queue next time."),
            ("", ""),
            ("When it is done", null),
            ("•", "Queue > When the Queue Finishes can disconnect, close ProTransfer, sleep the PC or shut it down.")));
        AddPage("Settings", TextPage(
            ("Settings (F6)", null),
            ("•", "Look: light, dark or the same as Windows."),
            ("•", "Transfers, confirmations, starting folder and the log file."),
            ("•", "Skip List: names of files and folders that are never sent or fetched. Capital letters count."),
            ("•", "Speed limit (on the Transfers page): a slider from 10% to 100% of your top speed."),
            ("", ""),
            ("Moving to a new PC", null),
            ("•", "Options > Back Up Sites and Settings saves everything in one file, locked with a password you choose."),
            ("•", "Options > Restore Sites and Settings brings it back.")));

        pages.SelectedIndexChanged += (_, _) => { for (var i = 0; i < all.Count; i++) all[i].Visible = i == pages.SelectedIndex; pages.Invalidate(); };
        pages.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var chosen = e.Index == pages.SelectedIndex;
            using (var back = new SolidBrush(chosen ? Theme.Hover : Theme.Field)) e.Graphics.FillRectangle(back, e.Bounds);
            if (chosen) using (var mark = new SolidBrush(Theme.Blue)) e.Graphics.FillRectangle(mark, e.Bounds.Left, e.Bounds.Top, 3, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, pages.Items[e.Index].ToString(), Font, new Rectangle(e.Bounds.Left + 10, e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        pages.SelectedIndex = 0;
        Theme.Dress(this);
    }

    void AddPage(string name, Panel page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        holder.Controls.Add(page);
        all.Add(page);
        pages.Items.Add(name);
    }

    Panel ShortcutsPage()
    {
        var page = new Panel();
        var y = 0;
        Group(page, S(0), ref y, "File lists",
            ("Enter", "Open folder or file"), ("Backspace", "Up a folder"), ("Tab", "Switch side"), ("F5", "Refresh"),
            ("Ctrl+T", "Transfer"), ("Ctrl+Q", "Add to queue"), ("Ctrl+O", "Open"), ("Ctrl+E", "Edit a server file"),
            ("Ctrl+M", "Move"), ("F2", "Rename"), ("Delete", "Delete"), ("Insert", "New folder"), ("Ctrl+Shift+Insert", "New file"),
            ("Ctrl+A", "Select all"), ("Num +", "Select by pattern"), ("Num -", "Unselect by pattern"), ("Num *", "Invert selection"));
        y = 0;
        Group(page, S(300), ref y, "Queue",
            ("Ctrl+Z", "Transfer the queue"), ("Delete", "Remove from queue"), ("Ctrl+R", "Retry selected"), ("Ctrl+Alt+R", "Retry all failed"),
            ("F11", "Restore queue"), ("Ctrl+L", "Load queue"), ("Ctrl+S", "Save queue"));
        y += S(12);
        Group(page, S(300), ref y, "Anywhere", ("F1", "Help"), ("F6", "Settings"), ("F8", "Quick Connect"));
        y += S(12);
        Group(page, S(300), ref y, "Log", ("Ctrl+C", "Copy"));
        return page;
    }

    void Group(Panel page, int x, ref int y, string heading, params (string Key, string What)[] rows)
    {
        page.Controls.Add(new Label { Text = heading, AutoSize = true, Location = new Point(x, y), Tag = "heading", Font = new Font("Segoe UI", 9, FontStyle.Bold), UseMnemonic = false });
        y += S(24);
        foreach (var (key, what) in rows)
        {
            page.Controls.Add(new Label { Text = key, AutoSize = true, Location = new Point(x + S(4), y), Font = new Font("Segoe UI", 9, FontStyle.Bold), UseMnemonic = false });
            page.Controls.Add(new Label { Text = what, AutoSize = true, Location = new Point(x + S(130), y), UseMnemonic = false });
            y += S(21);
        }
    }

    Panel TextPage(params (string Mark, string? Text)[] lines)
    {
        var page = new Panel();
        var y = 0;
        foreach (var (mark, text) in lines)
        {
            if (text == null)
            {
                page.Controls.Add(new Label { Text = mark, AutoSize = true, Location = new Point(0, y), Tag = "heading", Font = new Font("Segoe UI", 9, FontStyle.Bold), UseMnemonic = false });
                y += S(24);
                continue;
            }
            if (mark == "" && text == "") { y += S(12); continue; }
            page.Controls.Add(new Label { Text = mark, AutoSize = true, Location = new Point(S(4), y), Font = new Font("Segoe UI", 9, FontStyle.Bold), UseMnemonic = false });
            // A fixed width with room to spare, so wrapped lines are never cut off at the right.
            var high = TextRenderer.MeasureText(text, Font, new Size(S(500), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            page.Controls.Add(new Label { Text = text, AutoSize = false, Bounds = new Rectangle(S(40), y, S(530), high + S(4)), UseMnemonic = false });
            y += high + S(8);
        }
        return page;
    }
}
