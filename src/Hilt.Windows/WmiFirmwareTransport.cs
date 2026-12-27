using Hilt.Core.Firmware;

namespace Hilt.Windows;

/// <summary>
/// Reaches the firmware through the WMI class RW_GMWMI that the laptop's own BIOS publishes. No driver is needed.
/// Writing the 32-byte property runs the command; reading it back returns the answer.
/// </summary>
internal sealed class WmiFirmwareTransport : IFirmwareTransport
{
    private const string Property = "BufferBytes";

    private WmiConnection? _connection;
    private WmiObject? _instance;

    public void Send(FirmwareCommand command)
    {
        _instance ??= Find();
        _instance.SetBytes(Property, command.ToArray());
        _connection!.Update(_instance);
    }

    public byte[] Receive()
    {
        // A new query, because the object at hand holds the request and not the answer.
        using var fresh = Find();
        return fresh.Bytes(Property) ?? throw new InvalidOperationException("The firmware returned no data.");
    }

    private WmiObject Find()
    {
        _connection ??= new WmiConnection(@"root\WMI");
        return _connection.First("SELECT * FROM RW_GMWMI") ?? throw new InvalidOperationException("This laptop's firmware interface (RW_GMWMI) was not found.");
    }

    public void Reset()
    {
        _instance?.Dispose();
        _instance = null;
        _connection?.Dispose();
        _connection = null;
    }

    public void Dispose() => Reset();
}
