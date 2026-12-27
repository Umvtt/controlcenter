using Avalonia;
using Avalonia.Media;
using Hilt.Core.Control;
using Hilt.Core.Firmware;

namespace Hilt.App.ViewModels;

public sealed class KeyboardViewModel : Observable
{
    /// <summary>Colors that stay distinct on real keyboard LEDs.</summary>
    private static readonly string[] Presets = ["#FFFFFF", "#FFB33D", "#FF6A00", "#FF0000", "#FF0066", "#B400FF", "#3C28FF", "#0096FF", "#00FFC8", "#00FF28"];

    private readonly LaptopController _laptop;
    private readonly Func<Func<Task>, Task> _run;
    private bool _sending, _sendAgain, _hasChosen;
    private KeyboardZone _zone = KeyboardZone.Left;
    private double _hue, _saturation;
    private string _hex = "";

    public KeyboardViewModel(LaptopController laptop, Func<Func<Task>, Task> run)
    {
        _laptop = laptop;
        _run = run;
        Lighting = laptop.Settings.Lighting ?? new();
        _hasChosen = laptop.Settings is { Lighting: not null, ReapplyOnStart: true };
        Levels = new(level => Change(l => l with { Level = level }),
            (LightLevel.Off, "Off", ""), (LightLevel.Low, "Low", ""), (LightLevel.High, "High", ""));
        Effects = new(effect => Change(l => l with { Effect = effect }),
            (LightEffect.Static, "Steady", ""), (LightEffect.Breathing, "Breathing", ""),
            (LightEffect.ColorCycle, "Color cycle", ""), (LightEffect.Rainbow, "Rainbow", ""));
        Coloring = new(one => { Change(l => one ? l with { OneColor = true } : l with { OneColor = false }); LoadColor(); },
            (true, "One color", ""), (false, "Three zones", ""));
        Zones = new(zone => Zone = zone,
            (KeyboardZone.Left, "Left", ""), (KeyboardZone.Middle, "Middle", ""), (KeyboardZone.Right, "Right", ""));
        Swatches = [.. Presets.Select(p => { Rgb.TryParse(p, out var c); return new Swatch(p, new Command(() => SetColor(c))); })];
        ShowState();
        LoadColor();
    }

    public LightingSettings Lighting { get; private set; }

    /// <summary>Unlit until something was chosen or restored, because the app cannot read the current colors.</summary>
    public LightingSettings? Preview => _hasChosen ? Lighting : null;
    public bool ShowHint => CanSetLighting && !_hasChosen;
    public ChoiceGroup<LightLevel> Levels { get; }
    public ChoiceGroup<LightEffect> Effects { get; }
    public ChoiceGroup<bool> Coloring { get; }
    public ChoiceGroup<KeyboardZone> Zones { get; }
    public IReadOnlyList<Swatch> Swatches { get; }

    public bool CanSetLighting => _laptop.CanSetLighting;
    public bool UsesColor => IsOn && Lighting.Effect is (LightEffect.Static or LightEffect.Breathing);
    public bool IsOn => Lighting.Level != LightLevel.Off;
    public bool LightsPaused => _laptop.LightsPaused;
    public bool HasZones => !Lighting.OneColor && UsesColor;

    public IBrush SaturationScale
    {
        get
        {
            var full = FromHsv(_hue, 1);
            return new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new(Colors.White, 0), new(Color.FromRgb(full.R, full.G, full.B), 1) },
            };
        }
    }

    /// <summary>The zone being edited. Clicking the drawing changes it.</summary>
    public KeyboardZone Zone
    {
        get => _zone;
        set
        {
            if (value == KeyboardZone.All || !Set(ref _zone, value)) return;
            Zones.Show(z => z == value);
            LoadColor();
        }
    }

    public double Hue
    {
        get => _hue;
        set { if (Set(ref _hue, value)) SetColor(FromHsv(_hue, _saturation), keepSliders: true); }
    }

    public double Saturation
    {
        get => _saturation;
        set { if (Set(ref _saturation, value)) SetColor(FromHsv(_hue, _saturation), keepSliders: true); }
    }

    public string Hex
    {
        get => _hex;
        set
        {
            if (!Set(ref _hex, value)) return;
            Raise(nameof(HexIsWrong));
            if (Rgb.TryParse(value, out var color) && color != ZoneColor) SetColor(color, keepHex: true);
        }
    }

    public bool HexIsWrong => _hex.Length > 0 && !Rgb.TryParse(_hex, out _);

    private Rgb ZoneColor => Lighting.OneColor ? Lighting.Left : _zone switch
    {
        KeyboardZone.Middle => Lighting.Middle,
        KeyboardZone.Right => Lighting.Right,
        _ => Lighting.Left,
    };

    public void ShowState()
    {
        // While a change is on its way, the interface is ahead of the saved settings.
        if (!_sending && _laptop.Settings.Lighting is { } saved)
        {
            Lighting = saved;
            _hasChosen |= _laptop.LightsAreSet;
        }
        ShowOnly();
    }

    private void SetColor(Rgb color, bool keepSliders = false, bool keepHex = false)
    {
        Change(l => l.OneColor || _zone == KeyboardZone.Left ? l with { Left = color }
            : _zone == KeyboardZone.Middle ? l with { Middle = color } : l with { Right = color });
        LoadColor(keepSliders, keepHex);
    }

    private void LoadColor(bool keepSliders = false, bool keepHex = false)
    {
        var color = ZoneColor;
        if (!keepSliders)
        {
            var (hue, saturation) = ToHueAndSaturation(color);
            // White has no hue, so the slider stays where it was.
            if (saturation > 0) _hue = hue;
            _saturation = saturation;
        }
        if (!keepHex) _hex = color.ToString();
        RaiseAll();
    }

    private void Change(Func<LightingSettings, LightingSettings> change)
    {
        Lighting = change(Lighting);
        _hasChosen = true;
        ShowOnly();
        if (_sending) { _sendAgain = true; return; }
        _ = SendAsync();
    }

    private void ShowOnly()
    {
        Levels.Show(l => _hasChosen && l == Lighting.Level);
        Effects.Show(e => _hasChosen && e == Lighting.Effect);
        Coloring.Show(one => _hasChosen && one == Lighting.OneColor);
        Zones.Show(z => z == _zone);
        RaiseAll();
    }

    /// <summary>Dragging a slider makes hundreds of changes; only the newest is sent, at most about eight times a second.</summary>
    private async Task SendAsync()
    {
        _sending = true;
        try
        {
            do
            {
                _sendAgain = false;
                var lighting = Lighting;
                await _run(() => _laptop.SetLightingAsync(lighting));
                await Task.Delay(120);
            } while (_sendAgain);
        }
        finally { _sending = false; }
    }

    internal static Rgb FromHsv(double hue, double saturation)
    {
        byte Channel(double n)
        {
            var k = (n + hue / 60) % 6;
            return (byte)Math.Round(255 * (1 - saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return new Rgb(Channel(5), Channel(3), Channel(1));
    }

    internal static (double Hue, double Saturation) ToHueAndSaturation(Rgb c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), span = max - min;
        if (span == 0) return (0, 0);
        var hue = max == c.R ? (c.G - c.B) / span : max == c.G ? 2 + (c.B - c.R) / span : 4 + (c.R - c.G) / span;
        return ((hue * 60 + 360) % 360, span / max);
    }
}

public sealed record Swatch(string Color, Command Pick);
