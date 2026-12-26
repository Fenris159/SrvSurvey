using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace SrvSurvey.Desktop.Localization;

public static class LocalizationBehavior
{
    private static readonly ConditionalWeakTable<AvaloniaObject, TranslationState> States = [];

    public static readonly AttachedProperty<bool> EnabledProperty = AvaloniaProperty.RegisterAttached<
        AvaloniaObject,
        AvaloniaObject,
        bool
    >("Enabled", defaultValue: false);

    /// <summary>
    /// Marks a control whose bound text is game data or the user's own words, such as a system, body, station or
    /// commander name. That text stays as written even when it matches a catalog entry. The control's literal labels
    /// and the app's own placeholders, such as "Unknown system", are still translated.
    /// </summary>
    public static readonly AttachedProperty<bool> IsNameProperty = AvaloniaProperty.RegisterAttached<
        AvaloniaObject,
        AvaloniaObject,
        bool
    >("IsName", defaultValue: false, inherits: true);

    /// <summary>
    /// Marks a control whose bound text the user wrote, such as notes or the name of a preset. Any wording is possible
    /// there, so nothing bound is translated: the view model translates the text it supplies in place of a missing one.
    /// </summary>
    public static readonly AttachedProperty<bool> IsUserTextProperty = AvaloniaProperty.RegisterAttached<
        AvaloniaObject,
        AvaloniaObject,
        bool
    >("IsUserText", defaultValue: false, inherits: true);

    static LocalizationBehavior()
    {
        EnabledProperty.Changed.AddClassHandler<AvaloniaObject>(
            (_, eventArgs) =>
            {
                if (eventArgs.Sender is not AvaloniaObject target)
                {
                    return;
                }

                if (eventArgs.NewValue is true)
                {
                    EnableTranslation(target);
                }
                else
                {
                    DisableTranslation(target);
                }
            }
        );
    }

    public static void SetEnabled(AvaloniaObject target, bool value)
    {
        target.SetValue(EnabledProperty, value);
    }

    public static bool GetEnabled(AvaloniaObject target)
    {
        return target.GetValue(EnabledProperty);
    }

    public static void SetIsName(AvaloniaObject target, bool value)
    {
        target.SetValue(IsNameProperty, value);
    }

    public static bool GetIsName(AvaloniaObject target)
    {
        return target.GetValue(IsNameProperty);
    }

    public static void SetIsUserText(AvaloniaObject target, bool value)
    {
        target.SetValue(IsUserTextProperty, value);
    }

    public static bool GetIsUserText(AvaloniaObject target)
    {
        return target.GetValue(IsUserTextProperty);
    }

    internal static void TranslateLiteralProperties(AvaloniaObject target)
    {
        EnableTranslation(target);
    }

    private static void EnableTranslation(AvaloniaObject target)
    {
        if (!LocalizationCatalog.IsTranslationActive)
        {
            return;
        }

        TranslationState state = States.GetValue(target, _ => new TranslationState());
        WatchObjectProperty(target, ToolTip.TipProperty, state);
        WatchStringProperty(target, AutomationProperties.NameProperty, state);
        WatchStringProperty(target, AutomationProperties.HelpTextProperty, state);

        if (target is TextBlock textBlock)
        {
            WatchStringProperty(textBlock, TextBlock.TextProperty, state);
        }

        if (target is HeaderedContentControl headered)
        {
            WatchObjectProperty(headered, HeaderedContentControl.HeaderProperty, state);
        }

        if (target is ContentControl contentControl)
        {
            WatchObjectProperty(contentControl, ContentControl.ContentProperty, state);
        }

        if (target is MenuItem menuItem)
        {
            WatchObjectProperty(menuItem, MenuItem.HeaderProperty, state);
        }

        if (target is ToggleSwitch toggle)
        {
            WatchObjectProperty(toggle, ToggleSwitch.OnContentProperty, state);
            WatchObjectProperty(toggle, ToggleSwitch.OffContentProperty, state);
        }

        if (target is TextBox textBox)
        {
            WatchStringProperty(textBox, TextBox.PlaceholderTextProperty, state);
        }

        if (target is Window window)
        {
            WatchStringProperty(window, Window.TitleProperty, state);
        }
    }

    private static void DisableTranslation(AvaloniaObject target)
    {
        if (!States.TryGetValue(target, out TranslationState? state))
        {
            return;
        }

        state.Dispose();
        States.Remove(target);
    }

    private static void WatchStringProperty(
        AvaloniaObject target,
        StyledProperty<string?> property,
        TranslationState state
    )
    {
        if (!state.WatchedProperties.Add(property))
        {
            return;
        }

        state.Subscriptions.Add(
            target
                .GetObservable(property)
                .Subscribe(
                    new PropertyObserver<string?>(value => TranslateStringProperty(target, property, value, state))
                )
        );
    }

    private static void WatchObjectProperty(
        AvaloniaObject target,
        StyledProperty<object?> property,
        TranslationState state
    )
    {
        if (!state.WatchedProperties.Add(property))
        {
            return;
        }

        state.Subscriptions.Add(
            target
                .GetObservable(property)
                .Subscribe(
                    new PropertyObserver<object?>(value => TranslateObjectProperty(target, property, value, state))
                )
        );
    }

    private static void TranslateStringProperty(
        AvaloniaObject target,
        StyledProperty<string?> property,
        string? current,
        TranslationState state
    )
    {
        if (state.IsApplying || IsInvariantOverlayWindowTitle(target, property, current))
        {
            return;
        }

        string? translated = TranslateValue(target, property, current);
        if (!string.Equals(current, translated, StringComparison.Ordinal))
        {
            state.IsApplying = true;
            try
            {
                target.SetCurrentValue(property, translated);
            }
            finally
            {
                state.IsApplying = false;
            }
        }
    }

    private static string? TranslateValue(AvaloniaObject target, AvaloniaProperty property, string? current)
    {
        if (ShowsMarkedText(target, property, IsUserTextProperty))
        {
            return current;
        }

        return ShowsMarkedText(target, property, IsNameProperty)
            ? LocalizationCatalog.TranslateNamePlaceholder(current)
            : LocalizationCatalog.Translate(current);
    }

    private static bool ShowsMarkedText(AvaloniaObject target, AvaloniaProperty property, AttachedProperty<bool> mark)
    {
        if (!target.GetValue(mark) || property == TextBox.PlaceholderTextProperty)
        {
            return false;
        }

        // Parts that inherit the mark, such as list items and tooltips, only repeat the marked control's text.
        return !target.IsSet(mark) || BindingOperations.GetBindingExpressionBase(target, property) is not null;
    }

    private static bool IsInvariantOverlayWindowTitle(
        AvaloniaObject target,
        StyledProperty<string?> property,
        string? value
    )
    {
        return target is Window
            && property == Window.TitleProperty
            && value is not null
            && value.StartsWith("SrvSurvey", StringComparison.Ordinal)
            && value.EndsWith("overlay", StringComparison.Ordinal);
    }

    private static void TranslateObjectProperty(
        AvaloniaObject target,
        StyledProperty<object?> property,
        object? value,
        TranslationState state
    )
    {
        if (state.IsApplying || value is not string current)
        {
            return;
        }

        string? translated = TranslateValue(target, property, current);
        if (!string.Equals(current, translated, StringComparison.Ordinal))
        {
            state.IsApplying = true;
            try
            {
                target.SetCurrentValue(property, translated);
            }
            finally
            {
                state.IsApplying = false;
            }
        }
    }

    private sealed class TranslationState : IDisposable
    {
        public HashSet<AvaloniaProperty> WatchedProperties { get; } = [];

        public List<IDisposable> Subscriptions { get; } = [];

        public bool IsApplying { get; set; }

        public void Dispose()
        {
            foreach (IDisposable subscription in Subscriptions)
            {
                subscription.Dispose();
            }

            Subscriptions.Clear();
            WatchedProperties.Clear();
        }
    }

    private sealed class PropertyObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void OnNext(T value)
        {
            onNext(value);
        }
    }
}
