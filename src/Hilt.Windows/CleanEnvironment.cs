using System.Collections;
using System.Runtime.InteropServices;

namespace Hilt.Windows;

/// <summary>
/// Any program can set environment variables for its user, and Windows passes them on to the user's administrator
/// programs. Libraries read them: NVIDIA's writes a log to whatever file a variable names, and Windows finds some of its
/// own libraries through %SystemRoot%. So Hilt keeps only the variables of the computer, which only administrators can
/// change, and works out the few others itself.
/// </summary>
public static class CleanEnvironment
{
    /// <summary>Call before anything else. False when Windows did not say what belongs to the computer.</summary>
    public static bool Apply()
    {
        // Asked through functions that do not look at the variables.
        var windows = Path.GetDirectoryName(Environment.SystemDirectory)!;
        Set("SystemRoot", windows);
        Set("windir", windows);
        Set("SystemDrive", Path.GetPathRoot(windows)!.TrimEnd('\\'));

        var keep = Computer();
        if (keep is null) return false;
        keep["SystemRoot"] = keep["windir"] = windows;
        keep["SystemDrive"] = Path.GetPathRoot(windows)!.TrimEnd('\\');
        keep["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        keep["APPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        keep["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        foreach (var name in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(v => (string)v.Key).ToList())
            if (!keep.ContainsKey(name)) Set(name, null);
        foreach (var (name, value) in keep) Set(name, value);
        return true;
    }

    /// <summary>The variables of the computer without those of any user.</summary>
    private static Dictionary<string, string>? Computer()
    {
        if (!CreateEnvironmentBlock(out var block, 0, false)) return null;
        try
        {
            // "name=value" one after the other, each ending in a zero, with an empty one at the end.
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var next = block; Marshal.PtrToStringUni(next) is { Length: > 0 } entry; next += (entry.Length + 1) * sizeof(char))
                if (entry.IndexOf('=', 1) is > 0 and var split) all[entry[..split]] = entry[(split + 1)..];
            return all;
        }
        finally { DestroyEnvironmentBlock(block); }
    }

    /// <summary>Windows' two C libraries keep their own copies, and other libraries may ask those.</summary>
    private static void Set(string name, string? value)
    {
        if (name.Length == 0 || name[0] == '=') return; // The current folder of each drive, not a variable.
        _ = SetInNewLibrary(name, value ?? "");
        _ = SetInOldLibrary(name, value ?? "");
        Environment.SetEnvironmentVariable(name, value);
    }

    [DllImport("ucrtbase.dll", EntryPoint = "_wputenv_s", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)] private static extern int SetInNewLibrary(string name, string value);
    [DllImport("msvcrt.dll", EntryPoint = "_wputenv_s", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)] private static extern int SetInOldLibrary(string name, string value);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out nint block, nint user, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(nint block);
}
