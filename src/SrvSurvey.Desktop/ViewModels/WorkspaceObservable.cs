using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Data.Converters;

namespace SrvSurvey.Desktop.ViewModels;

public abstract class WorkspaceObservable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) => Changed(propertyName);

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Changed(name);
        return true;
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null) =>
        Set(ref field, value, propertyName);
}

internal sealed class WorkspaceCommand(Action execute, Func<bool>? enabled = null, bool guardExecute = true) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (!guardExecute || CanExecute(parameter))
        {
            execute();
        }
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class WorkspaceAsyncCommand(
    Func<Task> execute,
    Func<bool>? enabled = null,
    bool preventReentrancy = true
) : ICommand
{
    private bool executing;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => (!preventReentrancy || !executing) && (enabled?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        if (!preventReentrancy)
        {
            await execute();
            return;
        }

        executing = true;
        Refresh();
        try
        {
            await execute();
        }
        finally
        {
            executing = false;
            Refresh();
        }
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class WorkspaceParameterCommand(
    Action<object?> execute,
    Func<bool>? enabled = null,
    bool guardExecute = true
) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (!guardExecute || CanExecute(parameter))
        {
            execute(parameter);
        }
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class WorkspaceAsyncParameterCommand<T>(Func<T?, Task> execute, Func<T?, bool> enabled) : ICommand
    where T : class
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => enabled(parameter as T);

    public async void Execute(object? parameter)
    {
        var value = parameter as T;
        if (enabled(value))
        {
            await execute(value);
        }
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class WorkspaceTableSorter
{
    private static readonly ConcurrentDictionary<(Type RowType, string PropertyName), PropertyInfo?> PropertyCache =
        new();
    private string propertyName;
    private bool descending;

    public WorkspaceTableSorter(string propertyName = "", bool descending = false)
    {
        this.propertyName = propertyName;
        this.descending = descending;
    }

    public void Toggle(object? parameter)
    {
        if (parameter is not string requested || requested.Length == 0)
        {
            return;
        }

        if (propertyName.Equals(requested, StringComparison.Ordinal))
        {
            descending = !descending;
            return;
        }

        propertyName = requested;
        descending = false;
    }

    public IReadOnlyList<T> Apply<T>(
        IEnumerable<T> source,
        string? formattedColumn = null,
        Func<T, object?>? formattedValue = null
    )
    {
        if (propertyName.Length == 0)
        {
            return source is T[] existing ? existing : source.ToArray();
        }

        Func<T, object?>? key;
        if (propertyName == formattedColumn && formattedValue is not null)
        {
            key = formattedValue;
        }
        else
        {
            PropertyInfo? property = PropertyCache.GetOrAdd(
                (typeof(T), propertyName),
                static lookup => lookup.RowType.GetProperty(lookup.PropertyName)
            );
            key = property is null ? null : row => property.GetValue(row);
        }

        if (key is null)
        {
            return source is T[] existing ? existing : source.ToArray();
        }

        IOrderedEnumerable<T> ordered = descending
            ? source.OrderByDescending(key, SortValueComparer.Instance)
            : source.OrderBy(key, SortValueComparer.Instance);
        return ordered.ToArray();
    }

    public string Indicator(string requested)
    {
        if (!propertyName.Equals(requested, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return descending ? "↓" : "↑";
    }

    private sealed class SortValueComparer : IComparer<object?>
    {
        public static SortValueComparer Instance { get; } = new();

        public int Compare(object? left, object? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return 1;
            }

            if (right is null)
            {
                return -1;
            }

            if (left is string leftText && right is string rightText)
            {
                return StringComparer.CurrentCultureIgnoreCase.Compare(leftText, rightText);
            }

            if (left.GetType() == right.GetType() && left is IComparable comparable)
            {
                return comparable.CompareTo(right);
            }

            return StringComparer.CurrentCultureIgnoreCase.Compare(left.ToString(), right.ToString());
        }
    }
}

public sealed class WorkspaceSortIndicators
{
    private readonly Func<string, string> indicator;

    internal WorkspaceSortIndicators(Func<string, string> indicator) => this.indicator = indicator;

    public string this[string propertyName] => indicator(propertyName);
}

public sealed class WorkspaceSortIndicatorConverter : IValueConverter
{
    public static WorkspaceSortIndicatorConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is WorkspaceSortIndicators indicators && parameter is string propertyName
            ? indicators[propertyName]
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
