using System.Collections.Concurrent;

namespace Hilt.Core.Firmware;

/// <summary>The raw link to the firmware. Implementations are always called from one thread, one call at a time.</summary>
public interface IFirmwareTransport : IDisposable
{
    void Send(FirmwareCommand command);

    /// <summary>Returns the firmware's answer to the command sent last.</summary>
    byte[] Receive();

    /// <summary>Drops the current connection so the next call makes a new one.</summary>
    void Reset();
}

public sealed class FirmwareException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Serialises all firmware traffic on one background thread. The firmware has a single shared buffer, so a write
/// slipping between a request and its answer would corrupt the answer. If Windows hangs inside a call, callers get
/// an error after a timeout and later requests fail at once, so the interface never freezes.
/// </summary>
public sealed class FirmwareChannel : IDisposable
{
    private readonly IFirmwareTransport _transport;
    private readonly FirmwareTiming _timing;
    private readonly BlockingCollection<Action> _queue = new(boundedCapacity: 64);
    private readonly Thread _thread;
    private int _stalled;

    public FirmwareChannel(IFirmwareTransport transport, FirmwareTiming? timing = null)
    {
        _transport = transport;
        _timing = timing ?? FirmwareTiming.Default;
        _thread = new Thread(Run) { IsBackground = true, Name = "Firmware" };
        _thread.Start();
    }

    public Task<StatusReading> ReadStatusAsync() => Enqueue(() => Query<StatusReading>(FirmwareCommand.ReadStatus(), StatusReading.TryParse));

    public Task<InterfaceInfo> ReadInterfaceAsync() => Enqueue(() => Query<InterfaceInfo>(FirmwareCommand.ReadInterface(), InterfaceInfo.TryParse));

    /// <summary>Sends the commands back to back; no reading can slip in between.</summary>
    public Task SendAsync(params FirmwareCommand[] commands) => Enqueue(() =>
    {
        foreach (var command in commands)
        {
            if (!command.IsWrite) throw new ArgumentException("Only write commands can be sent without reading the answer.");
            Attempt(command.Name, () => _transport.Send(command));
            Thread.Sleep(_timing.AfterWrite);
        }
        return true;
    });

    private delegate bool Parser<T>(ReadOnlySpan<byte> reply, out T value);

    private T Query<T>(FirmwareCommand command, Parser<T> parse)
    {
        for (var attempt = 1; ; attempt++)
        {
            var reply = Attempt(command.Name, () =>
            {
                _transport.Send(command);
                return _transport.Receive();
            });
            if (parse(reply, out var value)) return value;
            if (attempt == _timing.Attempts)
                throw new FirmwareException($"The firmware's answer to \"{command.Name}\" was not valid: {Convert.ToHexString(reply)}");
            Thread.Sleep(_timing.BeforeRetry);
        }
    }

    private void Attempt(string name, Action action) => Attempt(name, () => { action(); return true; });

    private T Attempt<T>(string name, Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (e is not (OutOfMemoryException or FirmwareException))
            {
                // A stale handle (after sleep, or a restarted WMI service) is the usual cause: reconnect and retry.
                _transport.Reset();
                if (attempt == _timing.Attempts) throw new FirmwareException($"Could not {name}: {e.Message.Trim()}", e);
                Thread.Sleep(_timing.BeforeRetry);
            }
        }
    }

    private async Task<T> Enqueue<T>(Func<T> work)
    {
        if (Volatile.Read(ref _stalled) == 1) throw new FirmwareException("The firmware is not responding.");

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var abandoned = 0;
        try
        {
            if (!_queue.TryAdd(() =>
            {
                if (Volatile.Read(ref abandoned) == 1) return;
                try { done.TrySetResult(work()); }
                catch (Exception e) { done.TrySetException(e); }
            })) throw new FirmwareException("Too many firmware requests are waiting.");
        }
        catch (InvalidOperationException) { throw new FirmwareException("The firmware connection is closed."); }

        try
        {
            return await done.Task.WaitAsync(_timing.Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Volatile.Write(ref abandoned, 1);
            Volatile.Write(ref _stalled, 1);
            throw new FirmwareException("The firmware did not answer in time.");
        }
    }

    private void Run()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
            Volatile.Write(ref _stalled, 0);
        }
        _transport.Dispose();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
    }
}

public sealed record FirmwareTiming(TimeSpan AfterWrite, TimeSpan BeforeRetry, TimeSpan Timeout, int Attempts)
{
    public static readonly FirmwareTiming Default = new(
        TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(10), Attempts: 3);
}
