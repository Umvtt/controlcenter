using Avalonia;
using Avalonia.Controls;
using Hilt.Core.Control;
using Hilt.Core.Host;
using Hilt.Windows;

namespace Hilt.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows()) WindowsSystem.RestrictLibraries();
        var demo = args.Contains("--demo") || !OperatingSystem.IsWindows();
        var folder = DataFolder(demo);
        var log = new Log(Path.Combine(folder, "hilt.log"));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write($"Crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => log.Write($"Background error: {e.Exception}");

        using var instance = new SingleInstance(NamePrefix(log));
        if (args.Contains("--quit"))
            return instance.AskToQuit() && (!OperatingSystem.IsWindows() || WindowsSystem.WaitForOtherCopies(TimeSpan.FromSeconds(10))) ? 0 : 1;

        var store = new SettingsStore(Path.Combine(folder, "settings.json"));
        var system = demo ? new SimulatedSystem() : CreateWindowsSystem();

        // "--check report.txt" runs the read-only checks without a window.
        if (Array.IndexOf(args, "--check") is var index and >= 0)
        {
            using var laptop = new LaptopController(system, store, log.Write);
            laptop.CheckAsync().GetAwaiter().GetResult();
            File.WriteAllText(args.ElementAtOrDefault(index + 1) ?? "hilt-report.txt", Report.Create(laptop));
            return laptop.Support.Monitoring ? 0 : 1;
        }

        if (!instance.IsFirst)
        {
            if (OperatingSystem.IsWindows()) WindowsSystem.AllowOtherToFront();
            instance.AskToShow();
            return 0;
        }

        log.Write($"Hilt {Report.Version} started{(demo ? " in demo mode" : "")}.");
        using var controller = new LaptopController(system, store, log.Write);
        App.Services = new AppServices(controller, system, log, instance, StartHidden: args.Contains("--tray"), demo);
        if (store.LoadProblem is { } problem) log.Write(problem);
        var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        log.Write("Hilt closed.");
        return code;
    }

    private static string NamePrefix(Log log)
    {
        const string ordinary = @"Local\Hilt.8b0c5f3e.";
        if (!OperatingSystem.IsWindows()) return ordinary;
        try { return AdministratorNames.Enter(); }
        catch (System.ComponentModel.Win32Exception e)
        {
            // Running with less protected names is better than not running.
            log.Write($"Could not open the protected names: {e.Message}");
            return ordinary;
        }
    }

    private static ISystem CreateWindowsSystem() =>
        OperatingSystem.IsWindows() ? new WindowsSystem() : throw new PlatformNotSupportedException();

    /// <summary>
    /// Settings and log. The installed app keeps them beside itself in Program Files, where only administrators can
    /// write. In the usual folder inside the user's profile, any program could plant a link in place of a file and so
    /// trick Hilt, which is an administrator, into overwriting a file of Windows.
    /// </summary>
    private static string DataFolder(bool demo)
    {
        var folder = OperatingSystem.IsWindows() && WindowsSystem.IsInstalled
            ? Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hilt");
        return demo ? Path.Combine(folder, "Demo") : folder;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}

public sealed record AppServices(LaptopController Laptop, ISystem System, Log Log, SingleInstance? Instance, bool StartHidden, bool Demo);
