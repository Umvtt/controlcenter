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
        var demo = args.Contains("--demo") || !OperatingSystem.IsWindows();
        var folder = demo ? Path.Combine(Path.GetTempPath(), "Hilt-demo") : null;
        var log = new Log(Path.Combine(folder ?? AppFolder(Environment.SpecialFolder.LocalApplicationData), "hilt.log"));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write($"Crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => log.Write($"Background error: {e.Exception}");

        using var instance = new SingleInstance();
        if (args.Contains("--quit"))
        {
            instance.AskToQuit();
            return 0;
        }

        var store = new SettingsStore(Path.Combine(folder ?? AppFolder(Environment.SpecialFolder.ApplicationData), "settings.json"));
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

    private static ISystem CreateWindowsSystem() =>
        OperatingSystem.IsWindows() ? new WindowsSystem() : throw new PlatformNotSupportedException();

    private static string AppFolder(Environment.SpecialFolder folder) => Path.Combine(Environment.GetFolderPath(folder), "Hilt");

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}

public sealed record AppServices(LaptopController Laptop, ISystem System, Log Log, SingleInstance? Instance, bool StartHidden, bool Demo);
