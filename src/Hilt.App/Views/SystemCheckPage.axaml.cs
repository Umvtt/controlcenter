using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Hilt.App.ViewModels;

namespace Hilt.App.Views;

public sealed partial class SystemCheckPage : UserControl
{
    public SystemCheckPage() => InitializeComponent();

    private async void CopyReport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SystemCheckViewModel check || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(check.ReportText);
        await check.ShowCopiedAsync();
    }
}
