# Hilt

A small control center for the Casper Excalibur G911 on Windows 10 and 11: power modes, temperatures, fan speeds, keyboard lighting, screen refresh rate, and automatic switching when you plug in or unplug.

![Overview](docs/overview.png)

It has no driver, no background service, no account, and no code that connects to the internet. It is an independent project, not made or endorsed by Casper.

## Install

1. Open the newest run with a green check mark in [this list](../../actions/workflows/build.yml?query=branch%3Amain+event%3Apush+is%3Asuccess), and download **Hilt** at the bottom of the page. Never install a file from a run that belongs to a pull request: that is code somebody proposed, and nobody may have read it yet.
2. Unzip it and run `Hilt-setup.exe`. Windows warns about an unknown publisher because the file is not signed.
3. Close Casper's own Control Center first, if you have it. Both write to the same place.
4. Open **System check** in Hilt and confirm that everything passes.

Hilt asks for administrator rights because Windows only lets administrators talk to the laptop's firmware. Uninstall it from Windows Settings like any other app. That also removes its settings and log, which it keeps beside itself in `Program Files\Hilt\Data`.

## What it does

| | |
|---|---|
| **Power mode** | Office, Gaming or High Performance, from the window or the tray. Also sets the matching Windows power mode. |
| **Monitoring** | Processor and graphics temperature, fan speed and load, battery use and wear, memory. |
| **Keyboard** | One color or three zones, brightness, and four effects. |
| **Screen** | Refresh rate of the built-in screen. |
| **Automation** | Different power mode, refresh rate and lights for charger and battery. |

![Keyboard](docs/keyboard.png)

## How it stays safe

The laptop's BIOS offers a Windows interface (`RW_GMWMI`) that takes 32-byte commands. Some of them are dangerous: one stops the fans, and two that look like harmless reads change settings. So Hilt can only build four commands, all in [`FirmwareCommand.cs`](src/Hilt.Core/Firmware/FirmwareCommand.cs):

| Command | Bytes |
|---|---|
| Read temperatures and fans | `00 FA 00 02` |
| Read the interface version | `00 FA 01 02` |
| Set the power mode | `00 FB 00 03` + mode |
| Set the keyboard lights | `00 FB 00 01` + zone, color |

- On a computer that is not an Excalibur, not even another Casper, it sends nothing at all.
- If anything about the laptop is not as expected, the controls stay locked until you unlock them.
- The first start changes nothing until you choose something.
- While its window is open, it warns you if the processor or graphics chip is hot and its fan stands still.
- While the window is closed, it asks for no temperatures or loads, and the NVIDIA chip can sleep. Only if you have set the keyboard lights, it checks every ten seconds whether you changed the brightness with the keyboard.

One side effect to know about: reading the sensors also raises the firmware's "software may set the fans" flag, exactly as Casper's own app and the Linux drivers do. That changes nothing by itself. If another tool has set a fixed fan speed, that speed can then stay in force, so shut the laptop down completely after using such a tool.

## How it protects its administrator rights

An administrator program is a target: an ordinary program that can influence it becomes an administrator too. So Hilt

- is compiled to native code. The normal .NET runtime loads extra code named in the user's environment variables, before the program itself starts;
- drops the environment variables of the user as soon as it starts. NVIDIA's monitoring library, for example, writes to any file that one of them names;
- keeps its settings, log and report in Program Files, even when it is not installed, not in the user's profile, where any program can swap a file for a link;
- loads libraries only from its own folder and System32;
- starts with Windows only when it is installed in Program Files, through a task that only administrators can change;
- keeps the signals that open and close it in a place that only administrator programs can enter, so an ordinary program cannot close it or pretend to be it.

The build server tries these attacks on the finished setup file every time ([`smoke-test.ps1`](installer/smoke-test.ps1)). What remains: the files are not signed. A program that already runs on your account can keep Hilt from starting, for example with a variable that limits the memory of .NET programs: the runtime reads those before Hilt can drop them. That gives it no rights, and Hilt works again once the variable is gone. Any program of yours can replace a copy that is not installed, such as one you built yourself, before you start it, so install Hilt for everyday use. Such a copy also leaves `Program Files\Hilt\Data` behind.

## What it does not do

- **Set fan speeds by hand.** The firmware runs the fans, with a different curve for each power mode. A wrong manual value can stop a fan, and the firmware does not step in.
- **Switch graphics chips.** It takes effect at the next start and can leave the screen black.
- **Show the current power mode at first.** Asking for it resets it on this firmware, so Hilt only shows the mode it set itself.

## Build it yourself

On Windows, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download), the C++ build tools of Visual Studio, and [NSIS](https://nsis.sourceforge.io) for the setup file. Set `AVALONIA_TELEMETRY_OPTOUT=1` and `DOTNET_CLI_TELEMETRY_OPTOUT=1` first if you do not want the build tools to send usage data to their makers. Hilt itself never does.

```bash
dotnet run --project tests/Hilt.Tests
dotnet restore src/Hilt.App
dotnet publish src/Hilt.App -c Release -r win-x64 --no-restore -o dist/app
makensis -DVERSION=1.0.4 -DSOURCE="$PWD/dist/app" -DOUTPUT="$PWD/dist/Hilt-setup.exe" installer/hilt.nsi
```

`dotnet run --project src/Hilt.App -- --demo` opens the app with a simulated laptop. It also works on Linux.

| Folder | Content |
|---|---|
| `src/Hilt.Core` | Commands, checks, automation and settings. No Windows code. |
| `src/Hilt.Windows` | WMI, display, battery, NVIDIA readings and Task Scheduler. |
| `src/Hilt.App` | The interface, made with [Avalonia](https://avaloniaui.net). |
| `tests` | Tests for all of it, including clicks in the real window. |

## Sources

The code is written from scratch. The meaning of the bytes comes from public work on the same firmware: the [casper-wmi Linux driver proposal](https://lore.kernel.org/platform-driver-x86/), [thekayrasari/excalibur](https://github.com/thekayrasari/excalibur), [Skavces/linuxcalibur-control-center](https://github.com/Skavces/linuxcalibur-control-center), [czyj1145/Q-Control](https://github.com/czyj1145/Q-Control), [muhammedalbayrak1/excalibur-kontrol](https://github.com/muhammedalbayrak1/excalibur-kontrol), [soldsawn/ExcaliburReimagined](https://github.com/soldsawn/ExcaliburReimagined), [ardatz/xeliburcenter](https://github.com/ardatz/xeliburcenter) and [berkevnl/e-helper](https://github.com/berkevnl/e-helper).

The font is [IBM Plex Sans](https://github.com/IBM/plex), under the [Open Font License](src/Hilt.App/Assets/Fonts/OFL.txt).
