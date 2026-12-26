using System.Runtime.InteropServices;
using System.Text;
using Hilt.Core.Control;

namespace Hilt.App;

/// <summary>Text for a problem report. It has no serial number, user name or file paths.</summary>
public static class Report
{
    public static string Version { get; } = typeof(Report).Assembly.GetName().Version!.ToString(3);

    public static string Create(LaptopController laptop)
    {
        var text = new StringBuilder();
        text.AppendLine($"Hilt {Version} system check");
        text.AppendLine($"System:     {RuntimeInformation.OSDescription}");
        text.AppendLine($"Laptop:     {laptop.Machine.Manufacturer} / {laptop.Machine.Model}");
        text.AppendLine($"Board/BIOS: {laptop.Machine.Board} / {laptop.Machine.BiosVersion}");
        text.AppendLine($"Processor:  {laptop.Machine.Processor} ({laptop.Machine.ProcessorId})");
        text.AppendLine(laptop.Interface is { } i ? $"Firmware:   interface {i.Version}, model number {i.Sku}" : "Firmware:   interface not reported");
        text.AppendLine();
        foreach (var check in laptop.Support.Checks) text.AppendLine($"[{check.Outcome}] {check.Title}: {check.Detail}");
        text.AppendLine();
        text.AppendLine($"Power modes: {laptop.Support.Power}. Lighting: {laptop.Support.Lighting}. Unlocked: {laptop.Settings.Unlocked}. Last mode set: {laptop.AppliedMode?.ToString() ?? "none"}.");
        return text.ToString();
    }
}
