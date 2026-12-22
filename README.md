# SmartNetSwitch

One click to choose whether Windows goes out through **Wi-Fi** or **Ethernet**, while both stay connected.

Windows normally prefers the cable. That is the wrong choice when the cable is the slow link (powerline adapters, a 100 Mbps dock, a congested switch) and the Wi-Fi is faster. The usual fix is to open the adapter's advanced IPv4 settings and type an interface metric by hand, or to unplug the cable.

SmartNetSwitch does that with one click and then checks that it worked.

![Icon states](docs/icons.png)

*Blue: Wi-Fi. Green: Ethernet. Purple: another adapter such as a VPN. Gray: no route. Amber dot: Windows is not using the adapter you asked for. Light gray: a switch is in progress.*

## What makes it different

- **It shows the truth.** The icon reflects the adapter Windows really uses to reach the internet, not the setting you chose. It asks the routing table directly and is notified of changes, so there is no polling.
- **It verifies every switch.** After changing the metric it confirms the route moved. If Windows did not follow, it tries a stronger metric, and if that fails it tells you why.
- **It can move connections that are already open.** A download that started on the cable would otherwise stay on the cable. SmartNetSwitch can drop the established TCP connections of the adapter that lost, so applications reconnect over the new one. You can turn this off.
- **It repairs itself.** If something else resets the metric, it re-applies your preference once and shows an amber dot when the network still disagrees.
- **The taskbar icon is live.** Pin the shortcut and the pinned icon itself changes color with the active adapter.
- **No UAC prompt per click**, once installed.
- English and Spanish interface.

## Requirements

- Windows 11, x64. Windows 10 should work but has not been tested.
- [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)
- An administrator account. Changing an interface metric needs elevation.

## Install

Download `SmartNetSwitch.exe` from the Releases page, or [build it](#build).

There is no separate installer. The program installs itself:

1. Run `SmartNetSwitch.exe` from wherever you downloaded it. Nothing opens; a colored icon appears in the notification area, next to the clock. Look under the `^` arrow if you do not see it.
2. Right-click the icon and choose **Install…**
3. Windows asks for administrator permission once. Approve it.
4. A message confirms the installation. The downloaded file is no longer needed and can be deleted.
5. Optional: open Start, find SmartNetSwitch, right-click it and choose **Pin to taskbar**. The pinned icon changes color with the adapter in use.

### What installing does

| Change | Where | Why |
|---|---|---|
| Copies the program | `C:\Program Files\SmartNetSwitch\SmartNetSwitch.exe` | A fixed place that only administrators can modify. |
| Adds a shortcut | Start menu, named SmartNetSwitch | To launch it, click it to toggle, and pin it to the taskbar. |
| Starts it with Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` | So the icon is always there. Can be turned off from the menu. |
| Registers two scheduled tasks | `SmartNetSwitch Wifi` and `SmartNetSwitch Cable` | They run the switch with administrator rights, so Windows does not ask for permission on every click. |

Settings, icons and a log are kept in `%LOCALAPPDATA%\SmartNetSwitch`.

### Without installing

You can skip the installation and just run the file. Everything works the same, except that Windows asks for administrator permission on every switch.

### Uninstall

Right-click the icon and choose **Uninstall…**, or run `SmartNetSwitch.exe --uninstall`. It asks for confirmation and for administrator permission, then removes the program, the shortcuts, the scheduled tasks and the settings, and returns the Wi-Fi metric to automatic.

## Use

- **Left-click** the tray icon, or click the pinned shortcut, to switch to the other adapter.
- **Right-click** the tray icon for the menu.

| Menu item | What it does |
|---|---|
| First line (gray) | The adapter in use right now, with its address and link speed. |
| **Use Wi-Fi** / **Use Ethernet** | Pick an adapter explicitly. The check mark is your preference. |
| **Also move connections that are already open** | When checked, a switch drops the open connections of the other adapter so that downloads and apps reconnect over the new one. Uncheck it to let them finish where they are. |
| **Start with Windows** | Run in the notification area after you sign in. |
| **Language** | Same as Windows, English or Español. |
| **Install…** / **Uninstall…** | See [Install](#install). |
| **Exit** | Close the app. The adapter preference stays as it is. |

Command line:

| Command | Effect |
|---|---|
| `SmartNetSwitch.exe` | Toggle, if it is already running. Otherwise start in the tray. |
| `SmartNetSwitch.exe wifi` | Prefer Wi-Fi. |
| `SmartNetSwitch.exe cable` | Prefer Ethernet. |
| `SmartNetSwitch.exe --status \| Out-String` | Print the adapters, their metrics and the one in use. |
| `SmartNetSwitch.exe --install` / `--uninstall` | Install or remove. |

## How it works

Only the Wi-Fi adapter's interface metric is changed, for IPv4 and IPv6.

- **Prefer Wi-Fi:** the Wi-Fi metric is fixed at 5. If Windows still picks the cable, it is lowered to 1.
- **Prefer Ethernet:** the Wi-Fi metric goes back to automatic. If a fast Wi-Fi still wins, it gets a fixed metric worse than the cable's.

The Ethernet adapter is never modified and no adapter is disabled, so both links stay up and anything bound to a specific adapter keeps working.

To find the adapter in use, the app connects a UDP socket to a public address and reads the local address Windows assigned. A UDP connect sends no packets.

## Security

- The interface runs as a normal user. Only the switch itself runs elevated.
- Installed, the switch is run by two scheduled tasks (`SmartNetSwitch Wifi` and `SmartNetSwitch Cable`) with the highest privileges of the installing user. They execute the copy in `Program Files`, which standard processes cannot modify.
- Any program running as you can start those tasks. All they can do is switch the preferred adapter and drop your open TCP connections.
- The elevated process reads its settings from your profile and writes nothing to disk. It reports back over a named pipe restricted to the current user.

## Limitations

- Dropping open connections covers IPv4 TCP only. IPv6 connections stay where they are until they end on their own.
- With several Wi-Fi adapters, only the one that has a gateway is managed.
- A VPN or a virtual adapter with its own default route can win regardless of metrics. The icon turns purple when that happens.
- Group policy can stop Windows from keeping Wi-Fi connected while a cable is plugged in. SmartNetSwitch cannot override that.
- The live pinned icon relies on undocumented taskbar behavior. It was verified on Windows 11 build 26300 and may differ on other builds; the tray icon is always accurate.
- Developed and tested on a single machine so far. Reports from other hardware are welcome.

## Build

```powershell
dotnet publish src -c Release -o publish
```

The result is a single file, `publish\SmartNetSwitch.exe`. It needs the .NET 11 SDK.

## License

[MIT](LICENSE)
