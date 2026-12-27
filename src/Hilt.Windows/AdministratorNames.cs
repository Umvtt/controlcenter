using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Hilt.Windows;

/// <summary>
/// A private place for the names of Hilt's mutex and events that Windows only lets administrators into. Under ordinary
/// names, any program of the same user could create them first, and then close Hilt or keep it from starting. It is the
/// same place for everybody signed in to this computer, so two people cannot run Hilt at the same time either.
/// </summary>
public static class AdministratorNames
{
    private const string Name = "Hilt-8b0c5f3e", Everything = "D:P(A;;GA;;;BA)(A;;GA;;;SY)";
    private const int AlreadyExists = 183;

    /// <summary>Returns the start of names in there. It stays open until the program ends.</summary>
    /// <param name="alias">What this program calls the place. Windows takes each alias only once per program.</param>
    public static string Enter(string name = Name, string alias = Name)
    {
        var boundary = CreateBoundaryDescriptorW(name, 0);
        if (boundary == 0) throw new Win32Exception();
        nint rights = 0;
        try
        {
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var sid = new byte[administrators.BinaryLength];
            administrators.GetBinaryForm(sid, 0);
            if (!AddSIDToBoundaryDescriptor(ref boundary, sid)) throw new Win32Exception();
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(Everything, 1, out rights, 0)) throw new Win32Exception();

            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = rights };
            for (var attempt = 1; ; attempt++)
            {
                if (CreatePrivateNamespaceW(ref attributes, boundary, alias) != 0) return alias + @"\";
                var error = Marshal.GetLastPInvokeError();
                if (error != AlreadyExists) throw new Win32Exception(error);
                if (OpenPrivateNamespaceW(boundary, alias) != 0) return alias + @"\";
                // The other copy closed between the two calls. Then creating it works.
                if (attempt == 5) throw new Win32Exception();
            }
        }
        finally
        {
            LocalFree(rights);
            DeleteBoundaryDescriptor(boundary);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint Descriptor;
        public int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateBoundaryDescriptorW(string name, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AddSIDToBoundaryDescriptor(ref nint boundary, byte[] sid);
    [DllImport("kernel32.dll")] private static extern void DeleteBoundaryDescriptor(nint boundary);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreatePrivateNamespaceW(ref SecurityAttributes attributes, nint boundary, string prefix);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenPrivateNamespaceW(nint boundary, string prefix);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out nint descriptor, nint size);
}
