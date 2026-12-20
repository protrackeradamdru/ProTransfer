namespace ProTransfer;

/// <summary>The same log in a window of its own, as big as wanted.</summary>
sealed class LogWindow : Form
{
    public LogWindow(LogBox source, Func<int, int> scale)
    {
        Text = "Log";
        Icon = Pictures.Window();
        Font = new Font("Segoe UI", 9);
        BackColor = Color.White;
        StartPosition = FormStartPosition.Manual; // the owner places it
        ClientSize = new Size(scale(900), scale(560));
        MinimumSize = new Size(scale(300), scale(200));
        ShowInTaskbar = false;
        Padding = new Padding(scale(4), scale(4), 0, 0);

        var box = new LogBox();
        Controls.Add(box);
        Load += (_, _) =>
        {
            box.CopyFrom(source);
            source.Drawn += box.Append;
        };
        FormClosed += (_, _) => source.Drawn -= box.Append;
    }
}
