using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SrvSurvey.Desktop.Controls;

namespace SrvSurvey.Desktop.Tests.Controls;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class RestoringNumberBoxTests
{
    [AvaloniaFact]
    public void BlankZeroShowsEmptyTextForZeroAndCommitsBlankAsZero()
    {
        var box = new RestoringNumberBox
        {
            BlankZero = true,
            Minimum = 0,
            Maximum = 1_000_000,
            Number = 0,
        };
        var other = new TextBox();
        var window = new Window
        {
            Content = new StackPanel { Children = { box, other } },
        };
        window.Show();
        try
        {
            Assert.Equal("", box.Text);

            box.Focus();
            box.Text = "5000";
            other.Focus();
            Assert.Equal(5000, box.Number);
            Assert.Equal("5000", box.Text);

            box.Focus();
            box.Text = "";
            other.Focus();
            Assert.Equal(0, box.Number);
            Assert.Equal("", box.Text);
        }
        finally
        {
            window.Close();
        }
    }
}
