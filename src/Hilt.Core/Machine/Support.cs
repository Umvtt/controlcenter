using Hilt.Core.Firmware;

namespace Hilt.Core.Machine;

public sealed record MachineIdentity(string Manufacturer, string Model, string Board, string BiosVersion, string Processor, string ProcessorId);

public enum CheckOutcome { Pass, Warning, Fail }

public sealed record Check(string Title, CheckOutcome Outcome, string Detail);

public enum Access
{
    Allowed,
    /// <summary>Probably fine, but not confirmed for this exact machine: the owner has to unlock it.</summary>
    NeedsConsent,
    Blocked,
}

/// <summary>What the app may do on this machine, and why.</summary>
public sealed record Support(bool Monitoring, Access Power, Access Lighting, IReadOnlyList<Check> Checks)
{
    public static readonly Support Unknown = new(false, Access.Blocked, Access.Blocked, []);

    public static Support Evaluate(MachineIdentity machine, StatusReading? status, string? statusError,
        InterfaceInfo? version, string? versionError, bool vendorAppRunning)
    {
        var checks = new List<Check>();

        var isExcalibur = IsExcalibur(machine);
        var isG911 = isExcalibur && NamesG911(machine);
        checks.Add(isG911
            ? new("Laptop model", CheckOutcome.Pass, $"{machine.Model} is the model this app was made for.")
            : isExcalibur
                ? new("Laptop model", CheckOutcome.Warning, $"This reports itself as \"{machine.Model}\", not a G911. Controls stay locked until you unlock them.")
                : new("Laptop model", CheckOutcome.Fail, $"\"{machine.Manufacturer} {machine.Model}\" is not a Casper Excalibur. Nothing will be sent to it."));

        var modernProcessor = IsModernIntel(machine.ProcessorId);
        checks.Add(modernProcessor
            ? new("Processor", CheckOutcome.Pass, $"{machine.Processor}: uses the three-mode power scheme.")
            : new("Processor", CheckOutcome.Fail, $"{machine.Processor}: older than 11th-gen Intel or not recognised. Its power modes are numbered differently, so they stay off."));

        checks.Add(status is not null
            ? new("Sensors", CheckOutcome.Pass, $"The firmware answers: CPU {status.CpuTemperature} °C, fans {Rpm(status.CpuFanRpm)} and {Rpm(status.GpuFanRpm)}.")
            : new("Sensors", CheckOutcome.Fail, statusError ?? "The firmware did not return a believable reading."));

        var modernFirmware = version is { Version: >= InterfaceInfo.ThreeModePower };
        checks.Add(modernFirmware
            ? new("Power mode support", CheckOutcome.Pass, $"Firmware interface {version!.Version} supports Office, Gaming and High Performance.")
            : new("Power mode support", CheckOutcome.Warning, version is not null
                ? $"Firmware interface {version.Version} is older than {InterfaceInfo.ThreeModePower}. Power modes may be numbered differently."
                : versionError ?? "The firmware did not report its interface version."));

        checks.Add(vendorAppRunning
            ? new("Casper Control Center", CheckOutcome.Warning, "It is running. Both apps write to the same place, so close it to avoid settings changing back.")
            : new("Casper Control Center", CheckOutcome.Pass, "Not running, so nothing competes for the hardware."));

        var reachable = isExcalibur && status is not null;
        var lighting = !reachable ? Access.Blocked : isG911 ? Access.Allowed : Access.NeedsConsent;
        var power = !reachable || !modernProcessor ? Access.Blocked
            : isG911 && modernFirmware ? Access.Allowed
            : Access.NeedsConsent;
        return new Support(reachable, power, lighting, checks);
    }

    /// <summary>Casper also sells other computers, so its name alone is not enough.</summary>
    public static bool IsExcalibur(MachineIdentity machine) =>
        Has(machine.Model, "EXCALIBUR") || Has(machine.Board, "EXCALIBUR") || (Has(machine.Manufacturer, "CASPER") && NamesG911(machine));

    private static bool NamesG911(MachineIdentity machine) => Has(machine.Model, "G911") || Has(machine.Board, "G911");

    private static string Rpm(int? value) => value is null ? "unknown" : $"{value} rpm";

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows describes processors as "Intel64 Family 6 Model 141 Stepping 1".</summary>
    internal static bool IsModernIntel(string processorId)
    {
        var words = processorId.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 5 || !words[0].StartsWith("Intel", StringComparison.OrdinalIgnoreCase)) return false;
        if (!int.TryParse(words[2], out var family) || !int.TryParse(words[4], out var model)) return false;
        // Skylake, Kaby/Coffee Lake and Comet Lake are the older generations Casper sold with the four-mode scheme.
        return family == 6 && model is >= 140 and not (142 or 158 or 165 or 166);
    }
}
