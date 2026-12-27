using System.Runtime.InteropServices;

namespace Hilt.Windows;

/// <summary>
/// The few WMI calls Hilt needs, made directly through COM. The usual library (System.Management) cannot be compiled
/// to native code, and Hilt has to be: see the comment in Hilt.App.csproj.
/// Questions give up after 3 seconds and changes after 8. Only connecting can take longer if WMI itself hangs: Windows
/// gives up on that after two minutes.
/// </summary>
internal sealed unsafe class WmiConnection : IDisposable
{
    // Changes get longer, because they are not sent a second time: a late one could still arrive after that.
    private const int Timeout = 3000, UpdateTimeout = 8000;
    [ThreadStatic] private static bool _threadIsReady;
    private nint _services;

    public WmiConnection(string path)
    {
        // Once for each thread, and harmless when it is already set up, in either mode.
        if (!_threadIsReady) _ = CoInitializeEx(0, 0);
        _threadIsReady = true;
        Guid type = new("4590f811-1d3a-11d0-891f-00aa004b2e24"), contract = new("dc12a687-737f-11cf-884d-00aa004b2e24");
        Check(CoCreateInstance(in type, 0, 1, in contract, out var locator));
        var name = Marshal.StringToBSTR(path);
        try
        {
            const int useMaxWait = 0x80; // Gives up after two minutes instead of never.
            nint services;
            Check(((delegate* unmanaged<nint, nint, nint, nint, nint, int, nint, nint, nint*, int>)Method(locator, 3))(locator, name, 0, 0, 0, useMaxWait, 0, 0, &services));
            _services = services;
            Trust(services);
        }
        catch { Dispose(); throw; }
        finally { Marshal.FreeBSTR(name); Marshal.Release(locator); }
    }

    /// <summary>The first row of the answer, or null when there is none or this computer does not know the class.</summary>
    public WmiObject? First(string query)
    {
        nint language = Marshal.StringToBSTR("WQL"), text = Marshal.StringToBSTR(query), rows = 0;
        try
        {
            const int forwardOnly = 0x20, returnImmediately = 0x10;
            var asked = ((delegate* unmanaged<nint, nint, nint, int, nint, nint*, int>)Method(_services, 20))(_services, language, text, forwardOnly | returnImmediately, 0, &rows);
            if (asked == UnknownClass) return null;
            Check(asked);
            Trust(rows);
            nint row = 0;
            uint count = 0;
            var result = ((delegate* unmanaged<nint, int, uint, nint*, uint*, int>)Method(rows, 4))(rows, Timeout, 1, &row, &count);
            if (result == TimedOut) throw new TimeoutException("Windows did not answer in time.");
            if (result == UnknownClass) return null;
            Check(result);
            return count == 1 ? new WmiObject(row) : null;
        }
        finally
        {
            if (rows != 0) Marshal.Release(rows);
            Marshal.FreeBSTR(text);
            Marshal.FreeBSTR(language);
        }
    }

    /// <summary>Writes a changed row back.</summary>
    public void Update(WmiObject row)
    {
        const int updateOnly = 0x1, returnImmediately = 0x10;
        nint call = 0;
        Check(((delegate* unmanaged<nint, nint, int, nint, nint*, int>)Method(_services, 14))(_services, row.Pointer, updateOnly | returnImmediately, 0, &call));
        try
        {
            Trust(call);
            int status;
            var result = ((delegate* unmanaged<nint, int, int*, int>)Method(call, 6))(call, UpdateTimeout, &status);
            Check(result);
            if (result != 0) throw new TimeoutException("Windows did not answer in time.");
            Check(status);
        }
        finally { Marshal.Release(call); }
    }

    public void Dispose()
    {
        if (_services != 0) Marshal.Release(_services);
        _services = 0;
    }

    private const int TimedOut = 0x40004, UnknownClass = unchecked((int)0x80041010);

    /// <summary>Entry of a COM object's function table. 0 to 2 belong to IUnknown.</summary>
    internal static nint Method(nint instance, int index) => (*(nint**)instance)[index];

    /// <summary>Lets the WMI service act with Hilt's rights; without it the firmware's provider refuses the call.</summary>
    private static void Trust(nint proxy)
    {
        const uint sameAsDefault = 0xFFFFFFFF, call = 3, impersonate = 3;
        Check(CoSetProxyBlanket(proxy, sameAsDefault, sameAsDefault, -1, call, impersonate, 0, 0));
    }

    internal static void Check(int result)
    {
        if (result >= 0) return;
        throw result switch
        {
            unchecked((int)0x80041003) or unchecked((int)0x80070005) => new UnauthorizedAccessException("Windows denied access."),
            _ => new COMException($"Windows reported error 0x{result:X8}.", result),
        };
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid type, nint outer, uint context, in Guid contract, out nint instance);
    [DllImport("ole32.dll")] private static extern int CoSetProxyBlanket(nint proxy, uint authentication, uint authorization, nint server, uint level, uint impersonation, nint identity, uint capabilities);
}

internal sealed unsafe class WmiObject(nint pointer) : IDisposable
{
    private const ushort Int32 = 3, Boolean = 11, ByteArray = 0x2011;

    internal nint Pointer { get; private set; } = pointer;

    /// <summary>Null when the value is missing or of another type. WMI hands out unsigned numbers as signed ones.</summary>
    public long? Number(string name) => Read(name, v => v->Type == Int32 ? v->Number : (long?)null);

    public bool Flag(string name) => Read(name, v => v->Type == Boolean && v->Flag != 0);

    public byte[]? Bytes(string name) => Read(name, v =>
    {
        if (v->Type != ByteArray || v->Pointer == 0) return null;
        WmiConnection.Check(SafeArrayGetLBound(v->Pointer, 1, out var first));
        WmiConnection.Check(SafeArrayGetUBound(v->Pointer, 1, out var last));
        WmiConnection.Check(SafeArrayAccessData(v->Pointer, out var data));
        try { return new ReadOnlySpan<byte>((void*)data, last - first + 1).ToArray(); }
        finally { _ = SafeArrayUnaccessData(v->Pointer); }
    });

    public void SetBytes(string name, ReadOnlySpan<byte> bytes)
    {
        var array = SafeArrayCreateVector((ushort)(ByteArray & 0xFF), 0, (uint)bytes.Length);
        if (array == 0) throw new InvalidOperationException("Windows is out of memory.");
        var value = new Variant { Type = ByteArray, Pointer = array };
        try
        {
            WmiConnection.Check(SafeArrayAccessData(array, out var data));
            bytes.CopyTo(new Span<byte>((void*)data, bytes.Length));
            WmiConnection.Check(SafeArrayUnaccessData(array));
            fixed (char* text = name)
                WmiConnection.Check(((delegate* unmanaged<nint, char*, int, Variant*, int, int>)WmiConnection.Method(Pointer, 5))(Pointer, text, 0, &value, 0));
        }
        finally { _ = VariantClear(&value); }
    }

    private delegate T Reader<T>(Variant* value);

    private T Read<T>(string name, Reader<T> read)
    {
        var value = default(Variant);
        try
        {
            fixed (char* text = name)
                WmiConnection.Check(((delegate* unmanaged<nint, char*, int, Variant*, nint, nint, int>)WmiConnection.Method(Pointer, 4))(Pointer, text, 0, &value, 0, 0));
            return read(&value);
        }
        finally { _ = VariantClear(&value); }
    }

    public void Dispose()
    {
        if (Pointer != 0) Marshal.Release(Pointer);
        Pointer = 0;
    }

    /// <summary>Windows' VARIANT, 24 bytes on 64-bit.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public int Number;
        [FieldOffset(8)] public short Flag;
        [FieldOffset(8)] public nint Pointer;
    }

    [DllImport("oleaut32.dll")] private static extern int VariantClear(Variant* value);
    [DllImport("oleaut32.dll")] private static extern nint SafeArrayCreateVector(ushort type, int first, uint count);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayAccessData(nint array, out nint data);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayUnaccessData(nint array);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetLBound(nint array, uint dimension, out int bound);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetUBound(nint array, uint dimension, out int bound);
}
