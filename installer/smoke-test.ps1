# Installs the setup file on a build server, starts the real program, and removes it again.
$ErrorActionPreference = 'Stop'
$app = "$env:ProgramFiles\Hilt\Hilt.exe"
$data = "$env:ProgramFiles\Hilt\Data"
$out = New-Item dist\smoke -ItemType Directory -Force

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace Hilt -Name Native -MemberDefinition '[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out System.Drawing.Rectangle edges);' -ReferencedAssemblies System.Drawing.Primitives

function Assert($condition, $message) { if (-not $condition) { throw "FAILED: $message" } else { "ok: $message" } }
function Run($file, $arguments) { $p = Start-Process $file $arguments -PassThru; if (-not $p.WaitForExit(60000)) { throw "$file $arguments did not finish" }; $p.ExitCode }

# Another folder is refused on purpose, because only Program Files is protected.
Assert ((Run 'dist\Hilt-setup.exe' '/S /D=C:\Elsewhere') -eq 0) 'setup finishes'
Assert ((Test-Path $app) -and -not (Test-Path C:\Elsewhere)) 'the program is installed in Program Files'

# Attack: an ordinary program sets environment variables that make .NET programs load its code.
$evil = New-Item "$env:TEMP\evil" -ItemType Directory -Force
$mark = "$evil\RAN"
Set-Content "$evil\p.c" "#include <windows.h>`nBOOL WINAPI DllMain(HINSTANCE i, DWORD r, LPVOID p) { if (r == 1) { HANDLE h = CreateFileA(`"$($mark -replace '\\','/')`", GENERIC_WRITE, 0, 0, CREATE_ALWAYS, 0, 0); if (h != INVALID_HANDLE_VALUE) CloseHandle(h); } return TRUE; }"
gcc -shared -o "$evil\p.dll" "$evil\p.c"
if ($LASTEXITCODE) { throw 'gcc failed' }
$attack = @{ CORECLR_ENABLE_PROFILING = '1'; CORECLR_PROFILER = '{cf0d821e-299b-5307-a3d8-b283c03916dd}'; CORECLR_PROFILER_PATH = "$evil\p.dll" }
$attack.GetEnumerator() | ForEach-Object { Set-Item "env:$($_.Key)" $_.Value }
& tests\Hilt.Tests\bin\Release\net10.0\Hilt.Tests.exe -list classes | Out-Null
Assert (Test-Path $mark) 'attack: it works on an ordinary .NET program, so this test means something'
Remove-Item $mark
$attack.DOTNET_GCPath = "$evil\p.dll"; $env:DOTNET_GCPath = $attack.DOTNET_GCPath
[void](Run $app '--check')
Assert (-not (Test-Path $mark)) 'attack: it does nothing to Hilt'
@($attack.Keys) | ForEach-Object { Remove-Item "env:$_" }

# Attack: whoever starts Hilt names a file for it to overwrite.
Set-Content "$evil\victim.txt" 'untouched'
$code = Run $app "--check `"$evil\victim.txt`""
Assert ((Get-Content "$evil\victim.txt") -eq 'untouched') 'attack: the check does not write to a file named by others'
Get-Content "$data\report.txt"
Assert ($code -eq 1) 'the check says this computer is not supported'
Assert ((Get-Content "$data\report.txt" -Raw) -match 'is not a Casper Excalibur') 'and says why'

# Attack: an ordinary program leaves damaged settings in the profile for a copy that is not installed. An older Hilt
# read them there and copied them to a second name, which could have been a link to any file.
$profileFolder = New-Item "$env:LOCALAPPDATA\Hilt" -ItemType Directory -Force
Set-Content "$profileFolder\settings.json" 'damaged'
$loose = Start-Process dist\app\Hilt.exe '--tray' -PassThru
Start-Sleep 5
Assert (-not $loose.HasExited) 'a copy that is not installed starts'
Assert ((Run 'dist\app\Hilt.exe' '--quit') -eq 0) 'and closes when asked'
Assert (@(Get-ChildItem $profileFolder -Force).Count -eq 1) 'attack: it touches nothing in the profile'
Remove-Item $profileFolder -Recurse

# Attack: NVIDIA's library writes a log to a file named in a variable, and Hilt loads it as administrator. The build
# server has no NVIDIA driver, so this one stands in. It asks for the variable in each way a library can, and notes that
# it was really used. The variables of Windows itself are changed too, as any program can do for its user.
$fake = "$env:SystemRoot\System32\nvml.dll" # The only place where Hilt looks for it.
Assert (-not (Test-Path $fake)) 'there is no real NVIDIA library here'
Set-Content "$evil\n.c" @"
#include <windows.h>
#include <stdio.h>
typedef char *(__cdecl *ask)(const char *);
static void spoil(const char *name) { FILE *f = name ? fopen(name, "w") : 0; if (f) fclose(f); }
__declspec(dllexport) int nvmlInit_v2(void) {
  char name[1024], root[1024] = "";
  if (GetEnvironmentVariableA("__NVML_DBG_FILE", name, sizeof name)) spoil(name);
  spoil(((ask)GetProcAddress(LoadLibraryA("ucrtbase.dll"), "getenv"))("__NVML_DBG_FILE"));
  spoil(((ask)GetProcAddress(LoadLibraryA("msvcrt.dll"), "getenv"))("__NVML_DBG_FILE"));
  GetEnvironmentVariableA("windir", root, sizeof root);
  FILE *f = fopen("$($data -replace '\\','/')/used.txt", "w"); if (f) { fputs(root, f); fclose(f); }
  return 9;
}
"@
gcc -shared -o $fake "$evil\n.c"
if ($LASTEXITCODE) { throw 'gcc failed' }
$env:__NVML_DBG_FILE = "$evil\victim.txt"; $env:windir = $evil
Add-Type -Namespace Hilt -Name Fake -MemberDefinition "[DllImport(@`"$fake`")] public static extern int nvmlInit_v2();"
[void][Hilt.Fake]::nvmlInit_v2()
Assert ((Get-Item "$evil\victim.txt").Length -eq 0) 'attack: the library does destroy the file for an ordinary program'
Assert ((Get-Content "$data\used.txt") -eq $evil) 'attack: and sees the changed folder of Windows'
Set-Content "$evil\victim.txt" 'untouched'
Remove-Item "$data\used.txt"
$first = Start-Process $app -PassThru
for ($i = 0; $i -lt 20 -and -not (Test-Path "$data\used.txt"); $i++) { Start-Sleep 1 }
Start-Sleep 1
Assert (-not $first.HasExited -and $first.MainWindowHandle -ne 0) 'Hilt runs with changed variables'
Assert (Test-Path "$data\used.txt") 'attack: Hilt loaded the library'
Assert ((Get-Content "$evil\victim.txt") -eq 'untouched') 'attack: but the file is untouched'
Assert ((Get-Content "$data\used.txt") -eq $env:SystemRoot) 'attack: and Hilt uses the real folder of Windows'
Assert ((Run $app '--quit') -eq 0) 'and it closes when asked'
Remove-Item env:__NVML_DBG_FILE; $env:windir = $env:SystemRoot
# This script has the library open itself and cannot delete it, but it can move it away.
Move-Item $fake "$evil\nvml.dll"

# Attack: an ordinary program takes the names Hilt used to have before Hilt starts, and holds on to them.
$names = @((New-Object System.Threading.Mutex $true, 'Local\Hilt.8b0c5f3e.Running'))
$quit = New-Object System.Threading.EventWaitHandle $true, 'ManualReset', 'Local\Hilt.8b0c5f3e.Quit'

foreach ($mode in 'real', 'demo') {
    $first = if ($mode -eq 'demo') { Start-Process $app '--demo' -PassThru } else { Start-Process $app -PassThru }
    Start-Sleep 12
    $first.Refresh()
    Assert (-not $first.HasExited -and $first.Responding -and $first.MainWindowHandle -ne 0) "$mode`: the window is open and responding"
    # Windows fills in left, top, right and bottom. The invisible border may reach a few pixels past the edge.
    $edges = New-Object System.Drawing.Rectangle
    [void][Hilt.Native]::GetWindowRect($first.MainWindowHandle, [ref]$edges)
    $usable = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    "window: $($edges.X),$($edges.Y) to $($edges.Width),$($edges.Height); usable screen: $usable"
    Assert ($edges.Width -gt 0 -and $edges.X -ge $usable.Left - 8 -and $edges.Y -ge $usable.Top -and $edges.Width -le $usable.Right + 8 -and $edges.Height -le $usable.Bottom + 8) "$mode`: all of the window is on the screen"
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $picture = New-Object System.Drawing.Bitmap $screen.Width, $screen.Height
    [System.Drawing.Graphics]::FromImage($picture).CopyFromScreen(0, 0, 0, 0, $picture.Size)
    $picture.Save("$out\$mode.png")
    # Every library has to come from Windows, its virus scanner or Program Files, and nothing may talk to the network.
    $strange = $first.Modules.FileName | Where-Object { $_ -notlike "$env:SystemRoot\*" -and $_ -notlike "$env:ProgramFiles\Hilt\*" -and $_ -notlike "$env:ProgramData\Microsoft\Windows Defender\Platform\*" }
    Assert (-not $strange) "$mode`: no libraries from other places $strange"
    $network = @(Get-NetTCPConnection -OwningProcess $first.Id -ErrorAction Ignore) + @(Get-NetUDPEndpoint -OwningProcess $first.Id -ErrorAction Ignore)
    Assert ($network.Count -eq 0) "$mode`: no network connections"
    "memory: $([math]::Round($first.WorkingSet64 / 1MB)) MB, processor time after 12 s: $([math]::Round($first.TotalProcessorTime.TotalSeconds, 1)) s"

    Assert ((Run $app '') -eq 0) "$mode`: a second start hands over to the first"
    Assert (@(Get-Process Hilt).Count -eq 1) "$mode`: only one copy runs"
    Assert ((Run $app '--quit') -eq 0) "$mode`: it closes when asked"
    Assert $first.HasExited "$mode`: and is gone by the time that answers"
}

Assert (-not (Test-Path "$env:LOCALAPPDATA\Hilt") -and -not (Test-Path "$env:APPDATA\Hilt")) 'nothing is written where any program could redirect it'
$writers = Get-ChildItem "$env:ProgramFiles\Hilt" -Recurse -Force | ForEach-Object { (Get-Acl $_.FullName).Access } |
    Where-Object { $_.AccessControlType -eq 'Allow' -and ($_.FileSystemRights -band 0xD0156) -and $_.IdentityReference -notmatch 'Administrators|SYSTEM|TrustedInstaller|CREATOR OWNER' }
Assert (-not $writers) "only administrators can change the files $($writers.IdentityReference)"
Get-Content "$data\hilt.log"
Assert (-not (Select-String -Path "$data\hilt.log" -Pattern 'Crash|Interface error|Unexpected|Background error')) 'the log has no errors'

# When the program cannot be replaced, the old one has to stay complete.
$before = (Get-ChildItem "$env:ProgramFiles\Hilt" -File | Get-FileHash).Hash
$lock = [System.IO.File]::Open($app, 'Open', 'Read', 'Read')
Assert ((Run 'dist\Hilt-setup.exe' '/S') -eq 2) 'setup gives up when the file is in use'
$lock.Close()
Assert (-not (Compare-Object $before (Get-ChildItem "$env:ProgramFiles\Hilt" -File | Get-FileHash).Hash)) 'and changes nothing'

# Installing over a running copy has to replace it.
Start-Process $app '--tray'
Start-Sleep 5
Assert ((Run 'dist\Hilt-setup.exe' '/S') -eq 0) 'updating a running copy works'

Assert (-not (Get-Process Hilt -ErrorAction Ignore)) 'and closes it first'

$running = Start-Process $app '--tray' -PassThru
Start-Sleep 5
Assert ((Run "$env:ProgramFiles\Hilt\Uninstall.exe" '/S') -eq 0) 'the uninstaller starts while Hilt runs'
for ($i = 0; $i -lt 30 -and (Test-Path "$env:ProgramFiles\Hilt"); $i++) { Start-Sleep 1 }
Assert (-not (Test-Path "$env:ProgramFiles\Hilt")) 'nothing is left in Program Files'
Assert $running.HasExited 'and Hilt was closed'
