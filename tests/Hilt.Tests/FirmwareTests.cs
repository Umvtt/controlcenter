using System.Reflection;
using Hilt.Core.Firmware;
using Hilt.Core.Host;

namespace Hilt.Tests;

public class FirmwareCommandTests
{
    private static string Hex(FirmwareCommand command) => Convert.ToHexString(command.ToArray().AsSpan(0, 12));

    // Expected bytes come from the published Linux drivers and tools for this firmware, not from this code.
    [Fact] public void Status_request() => Assert.Equal("00FA00020000000000000000", Hex(FirmwareCommand.ReadStatus()));
    [Fact] public void Interface_request() => Assert.Equal("00FA01020000000000000000", Hex(FirmwareCommand.ReadInterface()));

    [Theory]
    [InlineData(PowerMode.HighPerformance, "00FB00030000000000000000")]
    [InlineData(PowerMode.Gaming, "00FB00030100000000000000")]
    [InlineData(PowerMode.Office, "00FB00030200000000000000")]
    public void Power_modes(PowerMode mode, string expected) => Assert.Equal(expected, Hex(FirmwareCommand.SetPowerMode(mode)));

    [Fact]
    public void Red_at_full_brightness_is_stored_blue_first() =>
        Assert.Equal("00FB0001060000000000FF12", Hex(FirmwareCommand.SetLight(KeyboardZone.All, LightEffect.Static, LightLevel.High, new(255, 0, 0))));

    [Fact]
    public void Left_zone_is_number_five() =>
        Assert.Equal("00FB00010500000033221131", Hex(FirmwareCommand.SetLight(KeyboardZone.Left, LightEffect.Breathing, LightLevel.Low, new(0x11, 0x22, 0x33))));

    [Fact]
    public void Off_sends_zeroes() =>
        Assert.Equal("00FB00010600000000000000", Hex(FirmwareCommand.SetLight(KeyboardZone.All, LightEffect.Rainbow, LightLevel.Off, new(1, 2, 3))));

    [Fact]
    public void Values_outside_the_known_range_cannot_be_sent()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCommand.SetPowerMode((PowerMode)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCommand.SetLight((KeyboardZone)0, LightEffect.Static, LightLevel.High, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCommand.SetLight(KeyboardZone.All, (LightEffect)9, LightLevel.High, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => FirmwareCommand.SetLight(KeyboardZone.All, LightEffect.Static, (LightLevel)3, default));
    }

    [Fact]
    public void There_is_no_other_way_to_make_a_command()
    {
        Assert.Empty(typeof(FirmwareCommand).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        var factories = typeof(FirmwareCommand).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(FirmwareCommand)).Select(m => m.Name).Order();
        Assert.Equal(["ReadInterface", "ReadStatus", "SetLight", "SetPowerMode"], factories);
    }

    [Fact]
    public void Callers_cannot_change_a_command_through_its_bytes()
    {
        var command = FirmwareCommand.ReadStatus();
        command.ToArray()[2] = 3;
        Assert.Equal("00FA00020000000000000000", Hex(command));
    }
}

public class ReplyTests
{
    // Captured from a real Excalibur: CPU 73 °C, GPU 72 °C, 2913 and 2793 rpm, brightness 2.
    private const string Captured = "00FA00024900000048000000610B0000E90A0000020000000000000000000000";

    [Fact]
    public void Reads_a_captured_answer()
    {
        Assert.True(StatusReading.TryParse(Convert.FromHexString(Captured), out var reading));
        Assert.Equal(new StatusReading(73, 72, 2913, 2793, LightLevel.High), reading);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00FA0002")]
    [InlineData("00FA00020000000000000000000000000000000000000000000000000000000000")] // The request itself, unanswered.
    [InlineData("00FA01024900000048000000610B0000E90A0000020000000000000000000000")] // Answer to another command.
    [InlineData("00FB00024900000048000000610B0000E90A0000020000000000000000000000")]
    [InlineData("00FA0002FF00000048000000610B0000E90A0000020000000000000000000000")] // 255 °C.
    public void Rejects_anything_doubtful(string hex) => Assert.False(StatusReading.TryParse(Convert.FromHexString(hex), out _));

    [Fact]
    public void An_impossible_fan_speed_is_unknown_but_keeps_the_rest()
    {
        Assert.True(StatusReading.TryParse(Convert.FromHexString("00FA00024900000000000000FFFF0000E90A0000070000000000000000000000"), out var reading));
        Assert.Equal(new StatusReading(73, null, null, 2793, null), reading);
    }

    [Fact]
    public void Interface_version()
    {
        Assert.True(InterfaceInfo.TryParse(Convert.FromHexString("0002010238" + new string('0', 54)), out var info));
        Assert.Equal(new InterfaceInfo(512, 56), info);
        Assert.False(InterfaceInfo.TryParse(FirmwareCommand.ReadInterface().ToArray(), out _));
    }

    /// <summary>These replies come from running the firmware code of a real G911 in Intel's ACPI simulator.</summary>
    [Theory]
    [InlineData("0002000037", 512, 0x37)]
    [InlineData("0002000036", 512, 0x36)]
    public void Interface_version_of_a_real_G911(string reply, int version, uint sku)
    {
        Assert.True(InterfaceInfo.TryParse(Convert.FromHexString(reply.PadRight(64, '0')), out var info));
        Assert.Equal(new InterfaceInfo(version, sku), info);
    }

    [Theory]
    [InlineData("")]               // the buffer after a light command
    [InlineData("00100000")]       // unknown command
    [InlineData("00FA0002470000003F000000")]
    [InlineData("1401020201")]     // the answer to another program's question
    public void Not_an_interface_version(string reply) =>
        Assert.False(InterfaceInfo.TryParse(Convert.FromHexString(reply.PadRight(64, '0')), out _));

    [Fact]
    public void Status_of_a_real_G911()
    {
        Assert.True(StatusReading.TryParse(Convert.FromHexString("00FA0002470000003F000000B80B0000F00A000001000000".PadRight(64, '0')), out var reading));
        Assert.Equal(new StatusReading(71, 63, 3000, 2800, LightLevel.Low), reading);
    }

    [Fact]
    public void Random_bytes_never_throw()
    {
        var random = new Random(1);
        for (var i = 0; i < 20_000; i++)
        {
            var bytes = new byte[random.Next(0, 40)];
            random.NextBytes(bytes);
            if (bytes.Length > 4 && i % 2 == 0) new byte[] { 0, 0xFA, 0, 2 }.CopyTo(bytes, 0);
            if (StatusReading.TryParse(bytes, out var r)) Assert.InRange(r.CpuTemperature, 5, 115);
            InterfaceInfo.TryParse(bytes, out _);
        }
    }
}

public class FirmwareChannelTests
{
    internal static readonly FirmwareTiming Fast = new(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(5), 3);

    [Fact]
    public async Task Reconnects_and_retries_after_a_failed_call()
    {
        var failures = 2;
        var firmware = new SimulatedFirmware { BeforeSend = _ => { if (failures-- > 0) throw new InvalidOperationException("stale"); } };
        using var channel = new FirmwareChannel(firmware, Fast);
        Assert.InRange((await channel.ReadStatusAsync()).CpuTemperature, 40, 90);
        Assert.Equal(2, firmware.Resets);
    }

    [Fact]
    public async Task Gives_up_with_a_clear_error()
    {
        var firmware = new SimulatedFirmware { BeforeSend = _ => throw new InvalidOperationException("no such class") };
        using var channel = new FirmwareChannel(firmware, Fast);
        var error = await Assert.ThrowsAsync<FirmwareException>(() => channel.ReadStatusAsync());
        Assert.Contains("no such class", error.Message);
    }

    [Fact]
    public async Task A_foreign_answer_is_asked_again()
    {
        var foreign = 1;
        var firmware = new SimulatedFirmware { AlterReply = r => { if (foreign-- > 0) r[2] = 1; return r; } };
        using var channel = new FirmwareChannel(firmware, Fast);
        await channel.ReadStatusAsync();
        Assert.Equal(2, firmware.Sent.Count);
    }

    [Fact]
    public async Task A_hang_becomes_an_error_and_recovers_when_it_ends()
    {
        using var hang = new ManualResetEventSlim();
        var firmware = new SimulatedFirmware { BeforeSend = _ => hang.Wait() };
        using var channel = new FirmwareChannel(firmware, Fast with { Timeout = TimeSpan.FromMilliseconds(150) });

        await Assert.ThrowsAsync<FirmwareException>(() => channel.ReadStatusAsync());
        var before = Environment.TickCount64;
        await Assert.ThrowsAsync<FirmwareException>(() => channel.ReadStatusAsync());
        Assert.InRange(Environment.TickCount64 - before, 0, 100); // Fails at once instead of waiting again.

        firmware.BeforeSend = null;
        hang.Set();
        for (var i = 0; i < 100; i++)
        {
            try { await channel.ReadStatusAsync(); return; }
            catch (FirmwareException) { await Task.Delay(20, TestContext.Current.CancellationToken); }
        }
        Assert.Fail("Did not recover.");
    }

    /// <summary>Calls that end in the same instant as their time limit must not leave the channel closed for good.</summary>
    [Fact]
    public async Task Answers_that_arrive_exactly_at_the_time_limit_never_lock_the_channel()
    {
        void Work(FirmwareCommand _) => Thread.SpinWait(Random.Shared.Next(200, 60_000));
        await Parallel.ForEachAsync(Enumerable.Range(0, 8), TestContext.Current.CancellationToken, async (_, stop) =>
        {
            for (var i = 0; i < 40; i++)
            {
                using var channel = new FirmwareChannel(new SimulatedFirmware { BeforeSend = Work }, Fast with { Timeout = TimeSpan.FromMilliseconds(1) });
                for (var n = 0; n < 25; n++)
                    await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => { try { await channel.ReadStatusAsync(); } catch (FirmwareException) { } }));
                // Nothing is running any more, so within moments the channel has to accept requests again.
                for (var wait = 0; ; wait++)
                {
                    try { await channel.ReadStatusAsync(); break; }
                    catch (FirmwareException e) when (e.Message != "The firmware is not responding.") { break; }
                    catch (FirmwareException) { Assert.True(wait < 100, "Locked for good."); }
                    await Task.Delay(20, stop);
                }
            }
        });
    }

    [Fact]
    public async Task A_command_that_timed_out_is_not_sent_again_on_top()
    {
        var firmware = new SimulatedFirmware { BeforeSend = _ => throw new TimeoutException("too slow") };
        using var channel = new FirmwareChannel(firmware, Fast);
        await Assert.ThrowsAsync<FirmwareException>(() => channel.SendAsync(FirmwareCommand.SetPowerMode(PowerMode.Office)));
        Assert.Equal(1, firmware.Resets);
    }

    [Fact]
    public async Task Requests_from_many_threads_never_mix()
    {
        var inside = 0;
        var overlaps = 0;
        var firmware = new SimulatedFirmware
        {
            BeforeSend = _ => { if (Interlocked.Increment(ref inside) != 1) overlaps++; Thread.Yield(); Interlocked.Decrement(ref inside); },
        };
        using var channel = new FirmwareChannel(firmware, Fast);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            if (i % 2 == 0) await channel.ReadStatusAsync();
            else await channel.SendAsync(FirmwareCommand.SetPowerMode(PowerMode.Office));
        })));
        Assert.Equal(0, overlaps);
        Assert.Equal(40, firmware.Sent.Count);
    }

    [Fact]
    public async Task Read_commands_cannot_be_sent_blind()
    {
        using var channel = new FirmwareChannel(new SimulatedFirmware(), Fast);
        await Assert.ThrowsAsync<ArgumentException>(() => channel.SendAsync(FirmwareCommand.ReadStatus()));
    }

    [Fact]
    public async Task Using_it_after_closing_is_an_error_not_a_crash()
    {
        var channel = new FirmwareChannel(new SimulatedFirmware(), Fast);
        channel.Dispose();
        await Assert.ThrowsAsync<FirmwareException>(() => channel.ReadStatusAsync());
    }
}

public class RandomReplyTests
{
    [Fact]
    public void No_reply_can_crash_the_reader_or_pass_with_impossible_numbers()
    {
        var random = new Random(5);
        for (var i = 0; i < 200_000; i++)
        {
            var reply = new byte[random.Next(40)];
            random.NextBytes(reply);
            if (reply.Length > 24 && random.Next(2) == 0)
            {
                // A right header and small numbers, so that the checks behind it are reached too.
                FirmwareCommand.ReadStatus().ToArray().AsSpan(0, 4).CopyTo(reply);
                for (var n = 4; n < 24; n++) if (n % 4 > 1) reply[n] = 0;
            }
            InterfaceInfo.TryParse(reply, out _);
            if (!StatusReading.TryParse(reply, out var status)) continue;
            Assert.Equal(32, Math.Min(32, reply.Length));
            Assert.InRange(status.CpuTemperature, 5, 115);
            Assert.True(status.CpuFanRpm is null or (>= 0 and <= 10_000));
            Assert.True(status.KeyboardLevel is null or LightLevel.Off or LightLevel.Low or LightLevel.High);
        }
    }
}
