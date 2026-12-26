using Avalonia;
using Avalonia.Controls;
using Hilt.App.ViewModels;

namespace Hilt.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == IsVisibleProperty || change.Property == WindowStateProperty) && DataContext is MainViewModel main)
            main.IsVisible = IsVisible && WindowState != WindowState.Minimized;
    }
}
