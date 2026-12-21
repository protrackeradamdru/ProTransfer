namespace ProTransfer;

/// <summary>Asks what to do when a file is already at the other end.</summary>
static class ExistsWindow
{
    public static ExistsAnswer Ask(IWin32Window owner, ExistsQuestion question)
    {
        var (here, there) = question.Upload ? ("On your PC", "On the server") : ("On the server", "On your PC");
        var (button, all) = ChoiceWindow.Show(owner,
            question.Upload ? "This file is already on the server" : "This file is already on your PC",
            $"{question.Name}\n\n{here}: {Describe(question.SourceSize, question.SourceDate)}\n{there}: {Describe(question.TargetSize, question.TargetDate)}",
            ["Skip", "Resume", "Overwrite"], 0, tick: "Do the same for the rest of the queue", enabled: [true, question.CanResume, true]);
        WhenExists? choice = button switch { 0 => WhenExists.Skip, 1 => WhenExists.Resume, 2 => WhenExists.Overwrite, _ => null };
        return new ExistsAnswer(choice, all);

        static string Describe(long size, DateTime? utc) =>
            utc is DateTime date ? $"{Display.Size(size)}, {Display.Date(date.ToLocalTime())}" : Display.Size(size);
    }
}
