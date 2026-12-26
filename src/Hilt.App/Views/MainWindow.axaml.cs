using Avalonia;
using Avalonia.Controls;
using Hilt.App.ViewModels;

namespace Hilt.App.Views;

public sealed partial class MainWindow : Window
{
    /// <summary>Room for the title bar and the window's borders.</summary>
    private static readonly Size Frame = new(24, 48);

    public MainWindow()
    {
        InitializeComponent();
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen)
            FitTo(new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling));
    }

    /// <summary>
    /// Shrinks the window until all of it fits beside the taskbar. A 1080p screen at 125% or 150% scaling has less
    /// room than the preferred size; the pages scroll when they need to.
    /// </summary>
    internal void FitTo(Size usable)
    {
        double width = Math.Max(320, usable.Width - Frame.Width), height = Math.Max(240, usable.Height - Frame.Height);
        (MinWidth, MinHeight) = (Math.Min(MinWidth, width), Math.Min(MinHeight, height));
        (Width, Height) = (Math.Min(Width, width), Math.Min(Height, height));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == IsVisibleProperty || change.Property == WindowStateProperty) && DataContext is MainViewModel main)
            main.IsVisible = IsVisible && WindowState != WindowState.Minimized;
    }
}
