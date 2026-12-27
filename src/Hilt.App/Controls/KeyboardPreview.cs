using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Hilt.Core.Control;
using Hilt.Core.Firmware;

namespace Hilt.App.Controls;

/// <summary>A drawing of the keyboard that shows the lighting as chosen. Clicking a third of it picks that zone.</summary>
public sealed class KeyboardPreview : Control
{
    private const double Units = 19, NumberPadStart = 15, NumberPadGap = 0.35;

    /// <summary>Key widths per row; every row adds up to 19. A negative number is an empty space.</summary>
    private static readonly double[][] Rows =
    [
        [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
        [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 1, 1, 1, 1],
        [1.5, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.5, 1, 1, 1, 1],
        [1.75, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.25, 1, 1, 1, 1],
        [2.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.75, 1, 1, 1, 1, 1],
        [1.25, 1, 1.25, 1.25, 5.25, 1, 1, 1, 1, 1, 2, 1, 1],
    ];

    public static readonly StyledProperty<LightingSettings?> LightingProperty = AvaloniaProperty.Register<KeyboardPreview, LightingSettings?>(nameof(Lighting));
    public static readonly StyledProperty<bool> PausedProperty = AvaloniaProperty.Register<KeyboardPreview, bool>(nameof(Paused));
    public static readonly StyledProperty<bool> ShowZonesProperty = AvaloniaProperty.Register<KeyboardPreview, bool>(nameof(ShowZones));
    public static readonly StyledProperty<KeyboardZone> ZoneProperty =
        AvaloniaProperty.Register<KeyboardPreview, KeyboardZone>(nameof(Zone), KeyboardZone.Left, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<IBrush?> MarkBrushProperty = AvaloniaProperty.Register<KeyboardPreview, IBrush?>(nameof(MarkBrush));

    public LightingSettings? Lighting { get => GetValue(LightingProperty); set => SetValue(LightingProperty, value); }
    public bool Paused { get => GetValue(PausedProperty); set => SetValue(PausedProperty, value); }
    public bool ShowZones { get => GetValue(ShowZonesProperty); set => SetValue(ShowZonesProperty, value); }
    public KeyboardZone Zone { get => GetValue(ZoneProperty); set => SetValue(ZoneProperty, value); }
    public IBrush? MarkBrush { get => GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }

    private readonly DispatcherTimer _timer;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private Window? _window;

    static KeyboardPreview()
    {
        AffectsRender<KeyboardPreview>(LightingProperty, PausedProperty, ShowZonesProperty, ZoneProperty, MarkBrushProperty);
        FocusableProperty.OverrideDefaultValue<KeyboardPreview>(false);
    }

    public KeyboardPreview() => _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => InvalidateVisual());

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.PropertyChanged += WindowChanged;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.PropertyChanged -= WindowChanged;
        _window = null;
        UpdateTimer();
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty || change.Property == Window.WindowStateProperty) UpdateTimer();
    }

    internal bool IsTicking => _timer.IsEnabled;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LightingProperty || change.Property == PausedProperty) UpdateTimer();
        if (change.Property == ShowZonesProperty) Cursor = ShowZones ? new Cursor(StandardCursorType.Hand) : null;
    }

    private void UpdateTimer() =>
        _timer.IsEnabled = _window is { IsVisible: true, WindowState: not WindowState.Minimized } && !Paused && Lighting is { Level: not LightLevel.Off, Effect: not LightEffect.Static };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ShowZones) Zone = ZoneAt(e.GetPosition(this).X / Bounds.Width);
    }

    private static KeyboardZone ZoneAt(double fraction) =>
        fraction < 1 / 3.0 ? KeyboardZone.Left : fraction < 2 / 3.0 ? KeyboardZone.Middle : KeyboardZone.Right;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 700 : available.Width;
        return new Size(width, width * 0.315);
    }

    public override void Render(DrawingContext context)
    {
        const double pad = 12;
        var unit = (Bounds.Width - 2 * pad) / (Units + NumberPadGap);
        var rowHeight = (Bounds.Height - 2 * pad) / (Rows.Length - 0.35);
        // A laptop's deck is dark in both themes; light only shows against dark.
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#0C1014")), null, new RoundedRect(new Rect(Bounds.Size), 10));

        var y = pad;
        for (var r = 0; r < Rows.Length; r++)
        {
            var height = r == 0 ? rowHeight * 0.65 : rowHeight;
            double x = 0;
            foreach (var width in Rows[r])
            {
                var left = pad + (x + (x >= NumberPadStart ? NumberPadGap : 0)) * unit;
                var key = new Rect(left + 1.5, y + 1.5, width * unit - 3, height - 3);
                var fraction = (key.Center.X - pad) / (Bounds.Width - 2 * pad);
                var light = LightAt(fraction);
                context.DrawRectangle(new SolidColorBrush(Mix(Color.Parse("#1A2027"), light, 0.30)), new Pen(new SolidColorBrush(Mix(Color.Parse("#28313A"), light, 0.95)), 1.4), new RoundedRect(key, 4));
                x += width;
            }
            y += height;
        }

        if (!ShowZones) return;
        var third = Bounds.Width / 3;
        var index = Zone switch { KeyboardZone.Middle => 1, KeyboardZone.Right => 2, _ => 0 };
        context.DrawRectangle(MarkBrush, null, new RoundedRect(new Rect(index * third + pad, Bounds.Height - 6, third - 2 * pad, 3), 1.5));
    }

    /// <summary>Color with its strength as alpha.</summary>
    private Color LightAt(double fraction)
    {
        if (Lighting is not { Level: not LightLevel.Off } lighting || Paused) return default;
        var strength = lighting.Level == LightLevel.High ? 1.0 : 0.55;
        var seconds = _clock.Elapsed.TotalSeconds;
        if (lighting.Effect == LightEffect.Breathing) strength *= 0.12 + 0.88 * (0.5 - 0.5 * Math.Cos(seconds * Math.PI / 2));

        var color = lighting.Effect switch
        {
            LightEffect.ColorCycle => ViewModels.KeyboardViewModel.FromHsv(seconds * 45 % 360, 1),
            LightEffect.Rainbow => ViewModels.KeyboardViewModel.FromHsv((fraction * 300 + 360 - seconds * 60 % 360) % 360, 1),
            _ when lighting.OneColor => lighting.Left,
            _ => ZoneAt(fraction) switch { KeyboardZone.Left => lighting.Left, KeyboardZone.Middle => lighting.Middle, _ => lighting.Right },
        };
        return Color.FromArgb((byte)(255 * strength), color.R, color.G, color.B);
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        amount *= to.A / 255.0;
        byte Channel(byte a, byte b) => (byte)(a + (b - a) * amount);
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}
