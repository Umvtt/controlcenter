using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Hilt.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));

    protected void RaiseAll() => PropertyChanged?.Invoke(this, new(null));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}

/// <summary>One option in a row of options. Setting <see cref="IsSelected"/> from the interface counts as picking it.</summary>
public sealed class Choice<T>(ChoiceGroup<T> group, T value, string label, string detail) : Observable
{
    private bool _isSelected;

    public T Value => value;
    public string Label => label;
    public string Detail => detail;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !_isSelected) group.Pick(this);
        }
    }

    internal void Mark(bool selected)
    {
        _isSelected = selected;
        Raise(nameof(IsSelected));
    }

    public override string ToString() => label;
}

public sealed class ChoiceGroup<T>
{
    private readonly Action<T> _picked;

    public IReadOnlyList<Choice<T>> Items { get; private set; }

    public ChoiceGroup(Action<T> picked, params (T Value, string Label, string Detail)[] options)
    {
        _picked = picked;
        Items = [.. options.Select(o => new Choice<T>(this, o.Value, o.Label, o.Detail))];
    }

    internal void Pick(Choice<T> choice)
    {
        foreach (var item in Items) item.Mark(item == choice);
        _picked(choice.Value);
    }

    /// <summary>Shows a selection without acting on it.</summary>
    public void Show(Func<T, bool> isSelected)
    {
        foreach (var item in Items)
        {
            var selected = isSelected(item.Value);
            if (item.IsSelected != selected) item.Mark(selected);
        }
    }
}
