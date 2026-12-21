using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ProTransfer;

/// <summary>Help > About: the copper-bar banner, who made it, the greets, and the terms.</summary>
static class AboutWindow
{
    public static void Show(Form owner, Func<int, int> S)
    {
        using var banner = Picture();
        var version = typeof(AboutWindow).Assembly.GetName().Version is Version v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
        using var window = new Form
        {
            Text = "About ProTransfer",
            Font = new Font("Segoe UI", 9),
            Icon = Pictures.Window(),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(S(600), S(400)),
        };
        var top = new Panel { Bounds = new Rectangle(0, 0, S(600), S(200)), Tag = "keep" };
        top.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (banner != null) g.DrawImage(banner, top.ClientRectangle);
            else g.Clear(Color.FromArgb(10, 12, 20));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var big = new Font("Segoe UI", 30, FontStyle.Bold);
            using var small = new Font("Segoe UI", 10);
            using var white = new SolidBrush(Color.White);
            using var grey = new SolidBrush(Color.FromArgb(185, 192, 205));
            g.DrawString("ProTransfer", big, white, S(26), S(52));
            g.DrawString($"Version {version}", small, grey, S(30), S(112));
        };
        var stripe = new Theme.Stripe { Dock = DockStyle.None, Bounds = new Rectangle(0, S(200), S(600), S(3)) };
        var y = S(222);
        Label Line(string text, bool heading = false)
        {
            var label = new Label { Text = text, AutoSize = true, Location = new Point(S(26), y), UseMnemonic = false, Tag = heading ? "heading" : null };
            if (heading) label.Font = new Font("Segoe UI", 9, FontStyle.Bold);
            y += S(heading ? 22 : 26);
            return label;
        }
        window.Controls.AddRange([top, stripe,
            Line("Made by ProtrackerAdamdru", heading: true),
            Line("Greets to Gawbul, DJ Misty, MonsterDonk and DJ Jax"),
            Line("Free for anyone to use. Given as it is: no support and no feature requests."),
            Line("Anyone who wants more is welcome to change their own copy.")]);
        var close = new Button { Text = "Close", Size = new Size(S(88), S(28)), Location = new Point(S(600) - S(102), S(400) - S(42)), DialogResult = DialogResult.Cancel };
        window.Controls.Add(close);
        window.AcceptButton = window.CancelButton = close;
        Theme.Dress(window);
        window.ShowDialog(owner);
    }

    static Image? Picture()
    {
        using var stream = typeof(AboutWindow).Assembly.GetManifestResourceStream("Banner.jpg");
        return stream == null ? null : Image.FromStream(stream);
    }
}
