using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]
// Hilt runs as administrator, so Windows libraries are only ever loaded from System32.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Hilt.Tests")]
