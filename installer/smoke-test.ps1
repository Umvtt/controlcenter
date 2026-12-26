# Installs the setup file on a build server, starts the real program, and removes it again.
$ErrorActionPreference = 'Stop'
$app = "$env:ProgramFiles\Hilt\Hilt.exe"
$out = New-Item dist\smoke -ItemType Directory -Force

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace Hilt -Name Native -MemberDefinition '[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out System.Drawing.Rectangle edges);' -ReferencedAssemblies System.Drawing.Primitives

function Assert($condition, $message) { if (-not $condition) { throw "FAILED: $message" } else { "ok: $message" } }
function Run($file, $arguments) { $p = Start-Process $file $arguments -PassThru; if (-not $p.WaitForExit(60000)) { throw "$file $arguments did not finish" }; $p.ExitCode }

Assert ((Run 'dist\Hilt-setup.exe' '/S') -eq 0) 'setup finishes'
Assert (Test-Path $app) 'the program is installed'

$code = Run $app "--check `"$out\report.txt`""
Get-Content "$out\report.txt"
Assert ($code -eq 1) 'the check says this computer is not supported'
Assert ((Get-Content "$out\report.txt" -Raw) -match 'is not a Casper Excalibur') 'and says why'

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
    "memory: $([math]::Round($first.WorkingSet64 / 1MB)) MB, processor time after 12 s: $([math]::Round($first.TotalProcessorTime.TotalSeconds, 1)) s"

    Assert ((Run $app '') -eq 0) "$mode`: a second start hands over to the first"
    Assert (@(Get-Process Hilt).Count -eq 1) "$mode`: only one copy runs"
    Assert ((Run $app '--quit') -eq 0) "$mode`: it closes when asked"
    Start-Sleep 1
    Assert $first.HasExited "$mode`: and is gone"
}

Get-Content "$env:LOCALAPPDATA\Hilt\hilt.log"
Assert (-not (Select-String -Path "$env:LOCALAPPDATA\Hilt\hilt.log" -Pattern 'Crash|Interface error|Unexpected|Background error')) 'the log has no errors'

# Installing over a running copy has to replace it.
Start-Process $app '--tray'
Start-Sleep 5
Assert ((Run 'dist\Hilt-setup.exe' '/S') -eq 0) 'updating a running copy works'

Assert ((Run "$env:ProgramFiles\Hilt\Uninstall.exe" '/S') -eq 0) 'the uninstaller starts'
for ($i = 0; $i -lt 30 -and (Test-Path "$env:ProgramFiles\Hilt"); $i++) { Start-Sleep 1 }
Assert (-not (Test-Path "$env:ProgramFiles\Hilt")) 'nothing is left in Program Files'
