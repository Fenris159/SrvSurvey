using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.Tests.Infrastructure;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class WaylandScreenSharePromptPresentationTests
{
    /// <summary>Verifies the permission prompt renders both actions and explains local screen-capture privacy.</summary>
    [AvaloniaFact]
    public void PromptRendersActionsAndPrivacyGuidance()
    {
        var dialog = new WaylandScreenSharePromptDialog();
        try
        {
            dialog.Show();
            HeadlessLayout.Flush(dialog);

            string text = string.Join(
                '\n',
                dialog
                    .GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Select(block => block.Text)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
            );
            Assert.Contains("display", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("does not transmit", text, StringComparison.OrdinalIgnoreCase);

            string?[] buttons = dialog
                .GetVisualDescendants()
                .OfType<Button>()
                .Select(button => button.Content?.ToString())
                .ToArray();
            Assert.Contains("Cancel", buttons);
            Assert.Contains("Continue to picker", buttons);
        }
        finally
        {
            dialog.Close();
        }
    }
}
