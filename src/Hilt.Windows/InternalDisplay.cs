using System.ComponentModel;
using System.Runtime.InteropServices;
using Hilt.Core.Host;

namespace Hilt.Windows;

/// <summary>Reads and changes the refresh rate of the laptop's own screen, never of an external monitor.</summary>
internal static class InternalDisplay
{
    public static DisplayState? Get()
    {
        if (FindDeviceName() is not { } device) return null;
        if (Mode(device, CurrentSettings) is not { } current) return null;

        var rates = new SortedSet<int>();
        for (var i = 0; Mode(device, i) is { } mode; i++)
        {
            if (mode.Width == current.Width && mode.Height == current.Height && mode.BitsPerPixel == current.BitsPerPixel && mode.Frequency > 1)
                rates.Add((int)mode.Frequency);
        }
        rates.Add((int)current.Frequency);
        return new DisplayState((int)current.Frequency, [.. rates]);
    }

    public static void Set(int hertz)
    {
        if (FindDeviceName() is not { } device || Mode(device, CurrentSettings) is not { } mode)
            throw new InvalidOperationException("The built-in screen was not found.");
        mode.Frequency = (uint)hertz;
        mode.Fields = FieldFrequency | FieldWidth | FieldHeight | FieldBitsPerPixel;

        Check(ChangeDisplaySettingsEx(device, ref mode, 0, TestOnly, 0));
        Check(ChangeDisplaySettingsEx(device, ref mode, 0, SaveToRegistry, 0));

        void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException($"Windows did not accept {hertz} Hz for the built-in screen (code {result}).");
        }
    }

    private static DevMode? Mode(string device, int index)
    {
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettingsEx(device, index, ref mode, 0) ? mode : null;
    }

    /// <summary>Finds the GDI name (such as \\.\DISPLAY1) of the screen attached through an internal connector.</summary>
    private static string? FindDeviceName()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Check(GetDisplayConfigBufferSizes(OnlyActivePaths, out var pathCount, out var modeCount));
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            var result = QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == InsufficientBuffer) continue; // A monitor was connected in between.
            Check(result);

            for (var i = 0; i < pathCount; i++)
            {
                if (paths[i].OutputTechnology is not (Internal or EmbeddedDisplayPort or EmbeddedUdi or Lvds)) continue;
                var name = new SourceName
                {
                    Type = GetSourceName,
                    Size = (uint)Marshal.SizeOf<SourceName>(),
                    AdapterId = paths[i].SourceAdapterId,
                    Id = paths[i].SourceId,
                };
                if (DisplayConfigGetDeviceInfo(ref name) == 0) return name.GdiName;
            }
            return null;
        }
        return null;

        static void Check(int result)
        {
            if (result != 0) throw new Win32Exception(result);
        }
    }

    private const int CurrentSettings = -1;
    private const uint TestOnly = 0x2, SaveToRegistry = 0x1;
    private const uint FieldBitsPerPixel = 0x40000, FieldWidth = 0x80000, FieldHeight = 0x100000, FieldFrequency = 0x400000;
    private const uint OnlyActivePaths = 0x2;
    private const int InsufficientBuffer = 122;
    private const uint GetSourceName = 1;
    private const uint Internal = 0x80000000, Lvds = 6, EmbeddedDisplayPort = 11, EmbeddedUdi = 13;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueTypeOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPixel, Width, Height, DisplayFlags, Frequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    /// <summary>DISPLAYCONFIG_PATH_INFO, 72 bytes.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct PathInfo
    {
        [FieldOffset(0)] public long SourceAdapterId;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(36)] public uint OutputTechnology;
    }

    /// <summary>DISPLAYCONFIG_MODE_INFO, 64 bytes; the content is not used.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct ModeInfo
    {
        [FieldOffset(0)] public uint InfoType;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    internal struct SourceName
    {
        public uint Type, Size;
        public long AdapterId;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string device, int mode, ref DevMode devMode, uint flags);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref DevMode devMode, nint window, uint flags, nint parameter);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths, ref uint modeCount, [Out] ModeInfo[] modes, nint topology);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);
}
