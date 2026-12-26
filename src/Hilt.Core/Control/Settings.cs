using System.Text.Json;
using System.Text.Json.Serialization;
using Hilt.Core.Firmware;

namespace Hilt.Core.Control;

public enum AppTheme { System, Light, Dark }

public sealed record LightingSettings
{
    public LightLevel Level { get; init; } = LightLevel.High;
    public LightEffect Effect { get; init; } = LightEffect.Static;
    public bool OneColor { get; init; } = true;
    public Rgb Left { get; init; } = new(0xFF, 0xB3, 0x3D);
    public Rgb Middle { get; init; } = new(0xFF, 0xB3, 0x3D);
    public Rgb Right { get; init; } = new(0xFF, 0xB3, 0x3D);

    public FirmwareCommand[] ToCommands()
    {
        var middle = OneColor ? Left : Middle;
        var right = OneColor ? Left : Right;
        var usesColor = Effect is LightEffect.Static or LightEffect.Breathing;
        if (Level == LightLevel.Off || !usesColor || (Left == middle && middle == right))
            return [FirmwareCommand.SetLight(KeyboardZone.All, Effect, Level, Left)];
        return
        [
            FirmwareCommand.SetLight(KeyboardZone.Left, Effect, Level, Left),
            FirmwareCommand.SetLight(KeyboardZone.Middle, Effect, Level, middle),
            FirmwareCommand.SetLight(KeyboardZone.Right, Effect, Level, right),
        ];
    }

    internal LightingSettings Sanitized() => this with
    {
        Level = Enum.IsDefined(Level) ? Level : LightLevel.High,
        Effect = Enum.IsDefined(Effect) ? Effect : LightEffect.Static,
    };
}

/// <summary>What to do when the charger is plugged in or removed. Null means "leave it alone".</summary>
public sealed record PowerRule
{
    public PowerMode? Mode { get; init; }
    public int? RefreshRate { get; init; }
    public bool LightsOff { get; init; }

    internal PowerRule Sanitized() => this with
    {
        Mode = Mode is { } m && Enum.IsDefined(m) ? m : null,
        RefreshRate = RefreshRate is >= 24 and <= 1000 ? RefreshRate : null,
    };
}

public sealed record AppSettings
{
    /// <summary>Null until a power mode or lighting is chosen in the app, so a first start changes nothing.</summary>
    public PowerMode? Mode { get; init; }
    public LightingSettings? Lighting { get; init; }

    public bool Automation { get; init; }
    public PowerRule PluggedIn { get; init; } = new();
    public PowerRule OnBattery { get; init; } = new();

    public bool ReapplyOnStart { get; init; } = true;
    public bool MatchWindowsPowerMode { get; init; } = true;
    public bool KeepInTray { get; init; } = true;
    public bool Unlocked { get; init; }
    public AppTheme Theme { get; init; } = AppTheme.System;

    internal AppSettings Sanitized() => this with
    {
        Mode = Mode is { } m && Enum.IsDefined(m) ? m : null,
        Lighting = Lighting?.Sanitized(),
        PluggedIn = (PluggedIn ?? new()).Sanitized(),
        OnBattery = (OnBattery ?? new()).Sanitized(),
        Theme = Enum.IsDefined(Theme) ? Theme : AppTheme.System,
    };
}

/// <summary>
/// Settings in one small JSON file. Saves go to a temporary file first, so a crash or power cut cannot leave
/// half a file. An unreadable file is set aside and defaults are used.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(), new RgbConverter() },
    };

    private readonly string _path;
    private readonly Lock _gate = new();

    public AppSettings Current { get; private set; }

    /// <summary>Set when the saved settings could not be read and defaults were used.</summary>
    public string? LoadProblem { get; }

    public SettingsStore(string path)
    {
        _path = path;
        Current = new AppSettings();
        if (!File.Exists(path)) return;
        try
        {
            Current = (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings()).Sanitized();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadProblem = "Your saved settings could not be read, so Hilt started with defaults.";
            try { File.Copy(path, path + ".unreadable", overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        lock (_gate)
        {
            var next = change(Current).Sanitized();
            if (next == Current) return next;
            Current = next;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
            File.Move(temporary, _path, overwrite: true);
            return next;
        }
    }

    private sealed class RgbConverter : JsonConverter<Rgb>
    {
        public override Rgb Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Rgb.TryParse(reader.GetString(), out var color)
                ? color : throw new JsonException("Expected a color such as #FFB33D.");

        public override void Write(Utf8JsonWriter writer, Rgb value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
