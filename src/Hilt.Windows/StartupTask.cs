using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Hilt.Windows;

/// <summary>
/// Starts Hilt at sign-in through Task Scheduler, the only way to start an administrator app without a prompt.
/// Only offered from Program Files: a file that any program could replace must not start with administrator rights.
/// For the same reason only administrators may change the task.
/// </summary>
internal static class StartupTask
{
    private const string Name = "Hilt";

    public static bool? Get(out string? reason)
    {
        if (!IsProtectedLocation(Environment.ProcessPath))
        {
            reason = "Install Hilt with its setup file to use this. Starting a copy from another folder with administrator rights would not be safe.";
            return null;
        }
        reason = null;
        return Run(out var xml, "/query", "/tn", Name, "/xml") == 0 &&
               StartsThis(xml, Environment.ProcessPath!, UserSid());
    }

    /// <summary>There is one task for the whole computer. It may belong to another user, or be switched off in Task Scheduler.</summary>
    internal static bool StartsThis(string xml, string path, string userSid) =>
        xml.Contains($"<Command>{SecurityElement.Escape(path)}</Command>", StringComparison.OrdinalIgnoreCase) &&
        xml.Contains($"<UserId>{userSid}</UserId>", StringComparison.OrdinalIgnoreCase) &&
        !xml.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase);

    private static string UserSid()
    {
        using var user = WindowsIdentity.GetCurrent();
        return user.User!.Value;
    }

    public static void Set(bool enabled)
    {
        if (!enabled)
        {
            if (Run(out _, "/query", "/tn", Name) == 0 && Run(out var output, "/delete", "/f", "/tn", Name) != 0)
                throw new InvalidOperationException($"Windows did not remove the startup task. {output.Trim()}");
            return;
        }
        if (!IsProtectedLocation(Environment.ProcessPath))
            throw new InvalidOperationException("Hilt has to be installed in Program Files to start with Windows.");

        // Beside the program, and never in the temporary folder: there, any program could swap the file before Task
        // Scheduler reads it, and so have its own command started as administrator.
        var file = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "startup-task.xml");
        try
        {
            File.WriteAllText(file, Describe(Environment.ProcessPath!, UserSid()), Encoding.Unicode);
            if (Run(out var output, "/create", "/f", "/tn", Name, "/xml", file) != 0)
                throw new InvalidOperationException($"Windows did not create the startup task. {output.Trim()}");
        }
        finally { File.Delete(file); }
    }

    internal static bool IsProtectedLocation(string? path) =>
        path is not null &&
        path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\", StringComparison.OrdinalIgnoreCase);

    internal static string Describe(string path, string userSid) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><SecurityDescriptor>O:BAD:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;{userSid})</SecurityDescriptor></RegistrationInfo>
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{userSid}</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{userSid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(path)}</Command><Arguments>--tray</Arguments></Exec></Actions>
        </Task>
        """;

    private static int Run(out string output, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(10_000))
        {
            _ = Task.WhenAll(text, errors).ContinueWith(t => t.Exception, TaskScheduler.Default); // Nobody reads them any more.
            process.Kill();
            throw new TimeoutException("Task Scheduler did not answer.");
        }
        output = text.Result + errors.Result;
        return process.ExitCode;
    }
}
