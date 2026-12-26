using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Tests.Localization;

[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizationBehaviorTests : IDisposable
{
    [AvaloniaTheory]
    [InlineData("de", "Einstellungen", "Anwenden", "Privat", "Öffentlich")]
    [InlineData("es", "Ajustes", "Aplicar", "Privado", "Público")]
    [InlineData("fr", "Paramètres", "Appliquer", "Privé", "Public")]
    [InlineData("pt-BR", "Configurações", "Aplicar", "Privado", "Público")]
    [InlineData("ru", "Настройки", "Применить", "Закрытый", "Открытый")]
    [InlineData("zh-Hans", "设置", "应用", "私有", "公开")]
    public void ApplicationStylesLocalizeControlsAndBindingUpdates(
        string language,
        string settings,
        string apply,
        string on,
        string off
    )
    {
        LocalizationCatalog.Initialize(language);
        var menu = new MenuItem { Header = "Settings" };
        var toggle = new ToggleSwitch { OnContent = "Private", OffContent = "Public" };
        var button = new Button { Content = "Apply" };
        var label = new TextBlock { Tag = "Settings" };
        label.Bind(TextBlock.TextProperty, new Binding(nameof(Control.Tag)) { Source = label });
        var window = new Window { Content = new StackPanel { Children = { menu, toggle, button, label } } };
        try
        {
            window.Show();
            Assert.Equal(settings, menu.Header);
            Assert.Equal(on, toggle.OnContent);
            Assert.Equal(off, toggle.OffContent);
            Assert.Equal(apply, button.Content);
            Assert.Equal(settings, label.Text);
            label.Tag = "Apply";
            Assert.Equal(apply, label.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData("de", "Chatbefehle verwenden")]
    [InlineData("es", "Uso de comandos de chat")]
    [InlineData("fr", "Utiliser les commandes du chat")]
    [InlineData("pt-BR", "Como usar comandos de chat")]
    [InlineData("ru", "Использование команд чата")]
    [InlineData("zh-Hans", "使用聊天指令")]
    public void CommandGuideTranslatesInstructionsAndPreservesCommandSyntax(string language, string title)
    {
        LocalizationCatalog.Initialize(language);
        Assert.Equal(title, LocalizationCatalog.Translate("Using chat commands"));
        const string source =
            ".mine rigs <number> — Set the positive rig capacity on the mapped deposit nearest to your current surface position. The count appears in brackets even when marker names are hidden. Example: .mine rigs 4.";
        string translated = LocalizationCatalog.Translate(source);
        Assert.StartsWith(".mine rigs <number> — ", translated, StringComparison.Ordinal);
        Assert.Contains(".mine rigs 4", translated, StringComparison.Ordinal);
        Assert.DoesNotContain("Set the positive rig capacity", translated, StringComparison.Ordinal);
    }

    [Fact]
    public void EnabledBehaviorTranslatesLiteralControlText()
    {
        LocalizationCatalog.Initialize("de");
        var textBlock = new TextBlock { Text = "Bodies" };

        LocalizationBehavior.SetEnabled(textBlock, true);

        Assert.Equal("Himmelskörper", textBlock.Text);
    }

    [Fact]
    public void EnabledBehaviorTranslatesBindingUpdatesWithoutReplacingBinding()
    {
        LocalizationCatalog.Initialize("de");
        var textBlock = new TextBlock();
        textBlock.Bind(
            TextBlock.TextProperty,
            new Binding(nameof(BoundText.Value)) { Source = new BoundText("Bodies") }
        );

        LocalizationBehavior.SetEnabled(textBlock, true);

        Assert.NotNull(BindingOperations.GetBindingExpressionBase(textBlock, TextBlock.TextProperty));

        textBlock.SetCurrentValue(TextBlock.TextProperty, "Close");

        Assert.Equal("Schließen", textBlock.Text);
        Assert.NotNull(BindingOperations.GetBindingExpressionBase(textBlock, TextBlock.TextProperty));
    }

    [Fact]
    public void EnabledBehaviorTranslatesLegacyAcceleratorVariant()
    {
        LocalizationCatalog.Initialize("de");
        var button = new Button { Content = "Close" };

        LocalizationBehavior.SetEnabled(button, true);

        Assert.Equal("Schließen", button.Content);
    }

    [Fact]
    public void EnabledBehaviorTranslatesContextMenuHeaders()
    {
        LocalizationCatalog.Initialize("de");
        var menuItem = new MenuItem { Header = "New bookmark" };

        LocalizationBehavior.SetEnabled(menuItem, true);

        Assert.Equal("Neues Lesezeichen", menuItem.Header);
    }

    [Fact]
    public void EnabledBehaviorTranslatesTooltipsAndAccessibilityNames()
    {
        LocalizationCatalog.Initialize("de");
        var button = new Button();
        ToolTip.SetTip(button, "Open category overlay settings");
        AutomationProperties.SetName(button, "Open category overlay settings");

        LocalizationBehavior.SetEnabled(button, true);

        Assert.Equal("Öffnen Sie die Kategorie-Overlay-Einstellungen", ToolTip.GetTip(button));
        Assert.Equal("Öffnen Sie die Kategorie-Overlay-Einstellungen", AutomationProperties.GetName(button));
    }

    [AvaloniaFact]
    public void OptionalBoundTooltipsRecoverAfterBlankValuesAreTranslated()
    {
        LocalizationCatalog.Initialize("de");
        var button = new Button { Tag = "" };
        button.Bind(ToolTip.TipProperty, new Binding(nameof(Control.Tag)) { Source = button });
        LocalizationBehavior.SetEnabled(button, true);
        Assert.Null(ToolTip.GetTip(button));

        button.Tag = "Open category overlay settings";
        Assert.Equal("Öffnen Sie die Kategorie-Overlay-Einstellungen", ToolTip.GetTip(button));

        button.Tag = "   ";
        Assert.Null(ToolTip.GetTip(button));

        button.Tag = "Close";
        Assert.Equal("Schließen", ToolTip.GetTip(button));
        Assert.NotNull(BindingOperations.GetBindingExpressionBase(button, ToolTip.TipProperty));
    }

    [AvaloniaFact]
    public void NameControlsKeepGameNamesButTranslateLabelsAndPlaceholders()
    {
        LocalizationCatalog.Initialize("de");
        Assert.NotEqual("Gold", LocalizationCatalog.FindExactTranslation("Silver"));
        var name = new TextBlock { Tag = "Silver" };
        name.Bind(TextBlock.TextProperty, new Binding(nameof(Control.Tag)) { Source = name });
        ToolTip.SetTip(name, "Open category overlay settings");
        LocalizationBehavior.SetIsName(name, true);
        var heading = new TextBlock { Text = "Silver" };
        var window = new Window { Content = new StackPanel { Children = { name, heading } } };
        try
        {
            window.Show();
            Assert.Equal("Silver", name.Text);
            Assert.Equal("Silber", heading.Text);
            Assert.Equal("Öffnen Sie die Kategorie-Overlay-Einstellungen", ToolTip.GetTip(name));

            name.Tag = "Unknown system";
            Assert.Equal(LocalizationCatalog.Translate("Unknown system"), name.Text);
            Assert.NotEqual("Unknown system", name.Text);

            name.Tag = "Apply";
            Assert.Equal("Apply", name.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("No notes")]
    [InlineData("Human settlement")]
    [InlineData("Silver")]
    public void UserTextIsNeverTranslated(string words)
    {
        LocalizationCatalog.Initialize("de");
        Assert.NotEqual(words, LocalizationCatalog.Translate(words));
        var text = new TextBlock { Tag = words };
        text.Bind(TextBlock.TextProperty, new Binding(nameof(Control.Tag)) { Source = text });
        LocalizationBehavior.SetIsUserText(text, true);
        var list = new ListBox { ItemsSource = new[] { words } };
        ToolTip.SetTip(list, "Open category overlay settings");
        LocalizationBehavior.SetIsUserText(list, true);
        var entry = new AutoCompleteBox { PlaceholderText = "Select or type a system" };
        LocalizationBehavior.SetIsUserText(entry, true);
        var window = new Window { Content = new StackPanel { Children = { text, list, entry } } };
        try
        {
            window.Show();
            Assert.True(LocalizationBehavior.GetIsUserText(text));
            Assert.Equal(words, text.Text);
            Assert.Equal([words], VisibleText(list));
            Assert.Equal("Öffnen Sie die Kategorie-Overlay-Einstellungen", ToolTip.GetTip(list));
            TextBox input = Assert.Single(entry.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(LocalizationCatalog.Translate("Select or type a system"), input.PlaceholderText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PartsOfANameControlKeepTheNameTheyRepeat()
    {
        LocalizationCatalog.Initialize("de");
        var button = new Button { Tag = "Silver" };
        button.Bind(ContentControl.ContentProperty, new Binding(nameof(Control.Tag)) { Source = button });
        button.Bind(ToolTip.TipProperty, new Binding(nameof(Control.Tag)) { Source = button });
        LocalizationBehavior.SetIsName(button, true);
        var list = new ListBox { ItemsSource = new[] { "Silver", "No notes" } };
        LocalizationBehavior.SetIsName(list, true);
        var entry = new AutoCompleteBox { PlaceholderText = "Select or type a system" };
        LocalizationBehavior.SetIsName(entry, true);
        var window = new Window { Content = new StackPanel { Children = { button, list, entry } } };
        try
        {
            window.Show();
            Assert.Equal(["Silver"], VisibleText(button));
            Assert.Equal(["Silver", LocalizationCatalog.Translate("No notes")], VisibleText(list));
            Assert.NotEqual("No notes", LocalizationCatalog.Translate("No notes"));
            TextBox input = Assert.Single(entry.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(LocalizationCatalog.Translate("Select or type a system"), input.PlaceholderText);
            Assert.NotEqual("Select or type a system", input.PlaceholderText);

            ToolTip.SetIsOpen(button, true);
            Assert.Equal("Silver", ToolTip.GetTip(button));
            AvaloniaProperty openTip = AvaloniaPropertyRegistry
                .Instance.GetRegisteredAttached(typeof(Button))
                .Single(property => property.OwnerType == typeof(ToolTip) && property.Name == "ToolTip");
            Assert.Equal(["Silver"], VisibleText(Assert.IsType<ToolTip>(button.GetValue(openTip))));
        }
        finally
        {
            ToolTip.SetIsOpen(button, false);
            window.Close();
        }
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("Commander", "Kommandant")]
    [InlineData("Settings", "Settings")]
    [InlineData("No Mans Land", "No Mans Land")]
    [InlineData("Location not reported", null)]
    [InlineData("WAITING FOR SYSTEM", null)]
    public void NamePlaceholdersAreTheOnlyNamesTranslated(string? source, string? expected)
    {
        LocalizationCatalog.Initialize("de");
        string actual = LocalizationCatalog.TranslateNamePlaceholder(source);
        if (expected is null)
        {
            Assert.NotEqual(source, actual);
            Assert.Equal(LocalizationCatalog.Translate(source), actual);
            return;
        }

        Assert.Equal(expected, actual);
    }

    private static string[] VisibleText(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty).ToArray();

    [AvaloniaFact]
    public void EnabledBehaviorPreservesKdeOverlayWindowTitle()
    {
        const string title = "SrvSurvey Galaxy Map search guidance overlay";
        LocalizationCatalog.Initialize("qps-ploc");
        var window = new Window { Title = title };

        LocalizationBehavior.SetEnabled(window, true);

        Assert.Equal(title, window.Title);
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
    }

    private sealed record BoundText(string Value);
}
