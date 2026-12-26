using EnumerationOptions = System.Management.EnumerationOptions;
using System.Management;
using Hilt.Core.Firmware;

namespace Hilt.Windows;

/// <summary>
/// Reaches the firmware through the WMI class RW_GMWMI that the laptop's own BIOS publishes. No driver is needed.
/// Writing the 32-byte property runs the command; reading it back returns the answer.
/// </summary>
internal sealed class WmiFirmwareTransport : IFirmwareTransport
{
    private const string Property = "BufferBytes";
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);

    private ManagementScope? _scope;
    private ManagementObject? _instance;

    public void Send(FirmwareCommand command)
    {
        _instance ??= Find();
        _instance[Property] = command.ToArray();
        _instance.Put(new PutOptions { Type = PutType.UpdateOnly, Timeout = CallTimeout });
    }

    public byte[] Receive()
    {
        // A new query, because a cached object would return the request instead of the answer.
        using var fresh = Find();
        return fresh[Property] as byte[] ?? throw new InvalidOperationException("The firmware returned no data.");
    }

    private ManagementObject Find()
    {
        if (_scope is null)
        {
            var scope = new ManagementScope(@"root\WMI", new ConnectionOptions { Timeout = CallTimeout });
            scope.Connect();
            _scope = scope;
        }

        using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM RW_GMWMI"),
            new EnumerationOptions { Timeout = CallTimeout, ReturnImmediately = true, Rewindable = false });
        using var results = searcher.Get();
        foreach (var result in results) return (ManagementObject)result;
        throw new InvalidOperationException("This laptop's firmware interface (RW_GMWMI) was not found.");
    }

    public void Reset()
    {
        _instance?.Dispose();
        _instance = null;
        _scope = null;
    }

    public void Dispose() => Reset();
}
