using System.Text.Json;
using System.Text.Json.Serialization;
using Hilt.Core.Firmware;

namespace Hilt.Core.Control;

public enum AppTheme { System, Light, Dark }

// These records use "set" and not "init": the generated reader would fill "init" properties that are missing in the
// file with zero instead of the defaults below.
public sealed record LightingSettings
{
    public LightLevel Level { get; set; } = LightLevel.High;
    public LightEffect Effect { get; set; } = LightEffect.Static;
    public bool OneColor { get; set; } = true;
    public Rgb Left { get; set; } = new(0xFF, 0xB3, 0x3D);
    public Rgb Middle { get; set; } = new(0xFF, 0xB3, 0x3D);
    public Rgb Right { get; set; } = new(0xFF, 0xB3, 0x3D);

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
    public PowerMode? Mode { get; set; }
    public int? RefreshRate { get; set; }
    public bool LightsOff { get; set; }

    internal PowerRule Sanitized() => this with
    {
        Mode = Mode is { } m && Enum.IsDefined(m) ? m : null,
        RefreshRate = RefreshRate is >= 24 and <= 1000 ? RefreshRate : null,
    };
}

public sealed record AppSettings
{
    /// <summary>Null until a power mode or lighting is chosen in the app, so a first start changes nothing.</summary>
    public PowerMode? Mode { get; set; }
    public LightingSettings? Lighting { get; set; }

    public bool Automation { get; set; }
    public PowerRule PluggedIn { get; set; } = new();
    public PowerRule OnBattery { get; set; } = new();

    public bool ReapplyOnStart { get; set; } = true;
    public bool MatchWindowsPowerMode { get; set; } = true;
    public bool KeepInTray { get; set; } = true;
    public bool Unlocked { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.System;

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
    private readonly string _path;
    private readonly Lock _gate = new();
    private bool _unsaved, _setAside = true;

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
            Current = (JsonSerializer.Deserialize(ReadPatiently(path), SettingsJson.Default.AppSettings) ?? new AppSettings()).Sanitized();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadProblem = "Your saved settings could not be read, so Hilt started with defaults.";
            SetAside();
        }
    }

    /// <summary>A virus scanner or backup may be using the file at this very moment.</summary>
    private static string ReadPatiently(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) when (attempt < 10) { Thread.Sleep(100); }
        }
    }

    private void SetAside()
    {
        try
        {
            File.Copy(_path, _path + ".unreadable", overwrite: true);
            _setAside = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _setAside = false; }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        lock (_gate)
        {
            var next = change(Current).Sanitized();
            if (next == Current && !_unsaved) return next;
            // The choice counts even if the disk refuses it. The next change then saves everything.
            Current = next;
            _unsaved = true;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (!_setAside) SetAside(); // It could not even be copied when Hilt started, and is about to be replaced.
            var temporary = _path + ".new";
            using (var file = File.Create(temporary))
            {
                file.Write(JsonSerializer.SerializeToUtf8Bytes(next, SettingsJson.Default.AppSettings));
                file.Flush(flushToDisk: true); // Otherwise a power cut could leave the new name with nothing in it.
            }
            File.Move(temporary, _path, overwrite: true);
            _unsaved = false;
            return next;
        }
    }
}

/// <summary>Generated while building, because a natively compiled program cannot work out its types while running.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, Converters = [typeof(RgbConverter)])]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

internal sealed class RgbConverter : JsonConverter<Rgb>
{
    public override Rgb Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && Rgb.TryParse(reader.GetString(), out var color)
            ? color : throw new JsonException("Expected a color such as #FFB33D.");

    public override void Write(Utf8JsonWriter writer, Rgb value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
