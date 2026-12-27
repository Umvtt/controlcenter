using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Hilt.Core.Firmware;
using Hilt.Windows;

namespace Hilt.Tests;

/// <summary>Sizes and layouts that Windows insists on. These run everywhere.</summary>
public class LayoutTests
{
#pragma warning disable CA1416 // Only sizes are computed.
    [Fact] public void Display_mode() => Assert.Equal(220, Marshal.SizeOf<InternalDisplay.DevMode>());
    [Fact] public void Display_path() => Assert.Equal(72, Marshal.SizeOf<InternalDisplay.PathInfo>());
    [Fact] public void Display_mode_info() => Assert.Equal(64, Marshal.SizeOf<InternalDisplay.ModeInfo>());
    [Fact] public void Display_source_name() => Assert.Equal(84, Marshal.SizeOf<InternalDisplay.SourceName>());

    [Fact]
    public void Startup_task_escapes_the_path() =>
        Assert.Contains(@"<Command>C:\Program Files\A &amp; B\Hilt.exe</Command>", StartupTask.Describe(@"C:\Program Files\A & B\Hilt.exe", "S-1-5-18"));

    [Fact]
    public void Startup_task_of_somebody_else_or_switched_off_does_not_count()
    {
        const string path = @"C:\Program Files\Hilt\Hilt.exe";
        var task = StartupTask.Describe(path, "S-1-5-21-1");
        Assert.True(StartupTask.StartsThis(task, path, "S-1-5-21-1"));
        Assert.False(StartupTask.StartsThis(task, path, "S-1-5-21-2"));
        Assert.False(StartupTask.StartsThis(task, @"C:\Program Files\Other\Hilt.exe", "S-1-5-21-1"));
        Assert.False(StartupTask.StartsThis(task.Replace("<Settings>", "<Settings><Enabled>false</Enabled>"), path, "S-1-5-21-1"));
    }
#pragma warning restore CA1416
}

/// <summary>Real Windows calls. Skipped elsewhere.</summary>
[SupportedOSPlatform("windows")]
[Collection("Alone")]
public class WindowsTests
{
    private static WindowsSystem System()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        return new WindowsSystem();
    }

    [Fact]
    public async Task Readings_are_plausible()
    {
        var system = System();
        system.Read();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        var reading = system.Read();
        Assert.InRange(reading.CpuLoad, 0, 100);
        Assert.InRange(reading.MemoryUsedGb, 0.1, reading.MemoryTotalGb);
        Assert.NotEmpty(system.GetIdentity().Processor);
        Assert.Contains("Family", system.GetIdentity().ProcessorId);
    }

    [Fact]
    public void Missing_hardware_is_quietly_absent()
    {
        var system = System();
        system.ReadBattery();
        system.ReadGpu();
        system.ReleaseGpu();
        system.GetDisplay();
        system.IsVendorAppRunning();
        Assert.Equal(StartupTask.IsProtectedLocation(Environment.ProcessPath), system.GetStartWithWindows(out var reason) is not null);
        Assert.Equal(StartupTask.IsProtectedLocation(Environment.ProcessPath), reason is null);
    }

    [Fact]
    public void Time_asleep_does_not_grow_while_awake()
    {
        var system = System();
        var before = system.TimeAsleep();
        Thread.Sleep(1500);
        Assert.InRange((system.TimeAsleep() - before).TotalMilliseconds, -50, 50);
    }

    /// <summary>The same user without administrator rights is what an ordinary program is.</summary>
    [Fact]
    public void Only_administrators_can_enter_the_protected_names()
    {
        System();
        Assert.SkipUnless(IsBuildServer, "Needs administrator rights.");
        const string place = "Hilt-test";
        using var user = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var sid = new byte[administrators.BinaryLength];
        administrators.GetBinaryForm(sid, 0);
        var pinned = GCHandle.Alloc(sid, GCHandleType.Pinned);
        try
        {
            var disable = new SidAndAttributes { Sid = pinned.AddrOfPinnedObject() };
            Assert.True(CreateRestrictedToken(user.AccessToken, 0, 1, ref disable, 0, 0, 0, 0, out var ordinary));
            using (ordinary)
            {
                const int accessDenied = 5;
                void Refused(string alias) => WindowsIdentity.RunImpersonated(ordinary, () =>
                    Assert.Equal(accessDenied, Assert.Throws<Win32Exception>(() => AdministratorNames.Enter(place, alias)).NativeErrorCode));
                Refused("one"); // Not before Hilt starts,
                var prefix = AdministratorNames.Enter(place, "two");
                using var mutex = new Mutex(false, prefix + "Running", out var created);
                Assert.True(created);
                using var second = new Mutex(false, AdministratorNames.Enter(place, "three") + "Running", out created);
                Assert.False(created); // where a second copy gets in,
                Refused("four"); // nor while it runs.
            }
        }
        finally { pinned.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public nint Sid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, uint disableCount, ref SidAndAttributes disable, uint deleteCount, nint delete, uint restrictCount, nint restrict, out SafeAccessTokenHandle result);

    [Fact]
    public void Repeated_connections_do_not_leak()
    {
        var system = System();
        const int calls = 300;

        // First on purpose, to know that this test notices one lost handle per call.
        var kept = new List<EventWaitHandle>();
        var leak = LowestGrowth(() => kept.Add(new EventWaitHandle(false, EventResetMode.ManualReset)), calls);
        kept.ForEach(k => k.Dispose());
        Assert.InRange(leak.Handles, calls - 60, int.MaxValue);

        var growth = LowestGrowth(() => system.ReadBattery(), calls);
        Assert.InRange(growth.Handles, int.MinValue, 60);
        Assert.InRange(growth.Memory, long.MinValue, 12_000_000);
    }

    /// <summary>
    /// The numbers are for the whole process, and Windows and .NET open and close things of their own at any time. That
    /// makes a single round jump now and then, but a leak grows in every round. So the lowest round counts.
    /// </summary>
    private static (int Handles, long Memory) LowestGrowth(Action work, int calls)
    {
        using var process = global::System.Diagnostics.Process.GetCurrentProcess();
        var rounds = new List<(int Handles, long Memory)>();
        for (var i = 0; i < calls; i++) work();
        for (var round = 0; round < 5; round++)
        {
            process.Refresh();
            var (handles, memory) = (process.HandleCount, process.PrivateMemorySize64);
            for (var i = 0; i < calls; i++) work();
            process.Refresh();
            rounds.Add((process.HandleCount - handles, process.PrivateMemorySize64 - memory));
        }
        Console.WriteLine($"Growth in each round of {calls} calls: {string.Join(", ", rounds.Select(r => $"{r.Handles} handles and {r.Memory / 1024} KB"))}");
        return (rounds.Min(r => r.Handles), rounds.Min(r => r.Memory));
    }

    [Fact]
    public async Task A_computer_without_the_firmware_class_gives_a_clear_error()
    {
        var system = System();
        Assert.SkipUnless(IsBuildServer, "Would find the real firmware on an Excalibur.");
        using var channel = new FirmwareChannel(system.OpenFirmware(), FirmwareChannelTests.Fast with { Timeout = TimeSpan.FromSeconds(30) });
        var error = await Assert.ThrowsAsync<FirmwareException>(() => channel.ReadInterfaceAsync());
        Assert.StartsWith("Could not read interface version", error.Message);
    }

    [Fact]
    public void Start_with_Windows_can_be_switched_on_and_off()
    {
        var system = System();
        Assert.SkipUnless(IsBuildServer && StartupTask.IsProtectedLocation(Environment.ProcessPath), "Only on a build server, from Program Files.");
        Assert.False(system.GetStartWithWindows(out _));
        system.SetStartWithWindows(false); // Nothing to remove is fine.
        system.SetStartWithWindows(true);
        Assert.True(system.GetStartWithWindows(out _));
        var rules = File.ReadAllText(@"C:\Windows\System32\Tasks\Hilt");
        Assert.Contains("--tray", rules);
#pragma warning disable CA1416
        var access = new FileInfo(@"C:\Windows\System32\Tasks\Hilt").GetAccessControl();
        var writers = access.GetAccessRules(true, true, typeof(global::System.Security.Principal.SecurityIdentifier)).Cast<global::System.Security.AccessControl.FileSystemAccessRule>()
            .Where(r => (r.FileSystemRights & (global::System.Security.AccessControl.FileSystemRights.WriteData | global::System.Security.AccessControl.FileSystemRights.ChangePermissions | global::System.Security.AccessControl.FileSystemRights.TakeOwnership)) != 0)
            .Select(r => r.IdentityReference.Value).Except(["S-1-5-18", "S-1-5-32-544"]);
#pragma warning restore CA1416
        Assert.Empty(writers);
#pragma warning disable CA1416
        Assert.Equal("S-1-5-32-544", access.GetOwner(typeof(global::System.Security.Principal.SecurityIdentifier))!.Value);
#pragma warning restore CA1416
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "startup-task.xml")));
        system.SetStartWithWindows(true);
        system.SetStartWithWindows(false);
        Assert.False(system.GetStartWithWindows(out _));
    }

    /// <summary>
    /// Creates a stand-in for the laptop's WMI class and sends real commands through Windows to it. It has no firmware
    /// behind it, so it hands back exactly the bytes it was given.
    /// </summary>
    [Fact]
    public void Commands_travel_through_Windows_unchanged()
    {
        var system = System();
        Assert.SkipUnless(IsBuildServer, "Only on a build server, never on a real laptop.");

        using var type = new ManagementClass(new ManagementScope(@"root\WMI"), new ManagementPath(), null);
        type["__CLASS"] = "RW_GMWMI";
        type.Properties.Add("InstanceName", CimType.String, false);
        type.Properties["InstanceName"].Qualifiers.Add("key", true);
        type.Properties.Add("Active", CimType.Boolean, false);
        type.Properties.Add("BufferBytes", CimType.UInt8, true);
        type.Put();
        try
        {
            using (var instance = type.CreateInstance())
            {
                instance["InstanceName"] = @"ACPI\PNP0C14\0x1_0";
                instance["Active"] = true;
                instance["BufferBytes"] = new byte[32];
                instance.Put();
            }

            using var firmware = system.OpenFirmware();
            foreach (var command in new[]
            {
                FirmwareCommand.ReadStatus(), FirmwareCommand.SetPowerMode(PowerMode.Office),
                FirmwareCommand.SetLight(KeyboardZone.Left, LightEffect.Static, LightLevel.High, new(1, 200, 255)),
            })
            {
                firmware.Send(command);
                Assert.Equal(command.ToArray(), firmware.Receive());
            }
            for (var i = 0; i < 300; i++)
            {
                firmware.Send(FirmwareCommand.SetPowerMode((PowerMode)(i % 3)));
                Assert.Equal(FirmwareCommand.SetPowerMode((PowerMode)(i % 3)).ToArray(), firmware.Receive());
                if (i % 50 == 0) firmware.Reset();
            }
            firmware.Reset();
            firmware.Send(FirmwareCommand.ReadStatus());
            Assert.Equal(FirmwareCommand.ReadStatus().ToArray(), firmware.Receive());
        }
        finally { type.Delete(); }
    }

    private static bool IsBuildServer => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
}

/// <summary>Runs after all other tests, with nothing beside it.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public sealed class Alone;
