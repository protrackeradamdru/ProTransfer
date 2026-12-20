namespace ProTransfer;

/// <summary>Asks what to do when a file is already at the other end.</summary>
static class ExistsWindow
{
    public static ExistsAnswer Ask(IWin32Window owner, ExistsQuestion question)
    {
        var skip = new TaskDialogButton("Skip");
        var resume = new TaskDialogButton("Resume") { Enabled = question.CanResume };
        var overwrite = new TaskDialogButton("Overwrite");
        var forAll = new TaskDialogVerificationCheckBox("Do the same for the rest of the queue");
        var (here, there) = question.Upload ? ("On your PC", "On the server") : ("On the server", "On your PC");
        var page = new TaskDialogPage
        {
            Caption = "ProTransfer",
            Heading = question.Upload ? "This file is already on the server" : "This file is already on your PC",
            Text = $"{question.Name}\n\n{here}: {Describe(question.SourceSize, question.SourceDate)}\n{there}: {Describe(question.TargetSize, question.TargetDate)}",
            Verification = forAll,
            Buttons = { skip, resume, overwrite },
            DefaultButton = skip,
            AllowCancel = true,
        };
        var answer = TaskDialog.ShowDialog(owner, page);
        WhenExists? choice = answer == skip ? WhenExists.Skip : answer == resume ? WhenExists.Resume : answer == overwrite ? WhenExists.Overwrite : null;
        return new ExistsAnswer(choice, forAll.Checked);

        static string Describe(long size, DateTime? utc) =>
            utc is DateTime date ? $"{Display.Size(size)}, {Display.Date(date.ToLocalTime())}" : Display.Size(size);
    }
}
