namespace ProTransfer;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        var window = new MainForm();
        Application.ThreadException += (_, e) => window.NoteProblem(e.Exception);
        Application.Run(window);
    }
}
