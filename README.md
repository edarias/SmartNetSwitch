<p align="center">
  <img src="assets/icon-256.png" width="96" alt="">
</p>

<h1 align="center">SmartNetSwitch</h1>

<p align="center">
  Choose whether Windows goes out through <b>Wi-Fi</b> or <b>Ethernet</b> with one click, while both stay connected.<br>
  No unplugging the cable, no digging through adapter settings, no guessing which one is in use.
</p>

<p align="center">
  <a href="../../releases/latest"><b>Download</b></a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#security">Security</a>
</p>

<p align="center">
  <img src="docs/icons.png" width="150" alt="The icon in each state: blue for Wi-Fi, green for Ethernet, purple for another adapter, gray for no route, an amber dot when Windows is not using the adapter you asked for, and light gray while switching">
</p>

---

## The problem

Your PC has a cable plugged in and Wi-Fi connected at the same time. Windows sends everything through the
cable, because it assumes the cable is the better link.

Often it is not. The cable may run through **powerline adapters**, a **100 Mbps dock or switch**, or an old
router port, while the Wi-Fi next to it is twice as fast. Your downloads crawl along the slow link and the
fast one sits idle.

Check which adapter Windows is using right now, and how fast each link claims to be, in PowerShell:

```powershell
(Find-NetRoute -RemoteIPAddress 1.1.1.1)[0].InterfaceAlias
Get-NetAdapter -Physical | Select-Object Name, Status, LinkSpeed
```

If the first line says `Ethernet` and you know your Wi-Fi is the faster one, this tool is for you.

## Why the usual fixes fall short

- **Unplugging the cable or disabling the adapter** works, but you lose the wired link completely, including
  anything that depends on it, and you have to remember to put it back.
- **Setting the interface metric by hand** is the official answer: `ncpa.cpl`, adapter properties, IPv4,
  Advanced, clear "Automatic metric", type a number. It needs administrator rights, it is five dialogs deep,
  and you repeat it every time you want to go back.
- **Nothing tells you whether it worked.** Windows gives no sign of which adapter it is really using. Forum
  threads titled "interface metrics no longer work in Windows 11" are full of people who changed a number
  and could not tell that a VPN, a virtual adapter or an automatic metric had won anyway.
- **Connections that are already open do not move.** A download that started on the cable stays on the cable
  until it ends, whatever you change afterwards.

## The fix

SmartNetSwitch sits next to the clock and shows the adapter Windows is **really** using. One click switches
to the other one, checks that Windows followed, and moves the connections that were already open.

1. [Download](../../releases/latest) `SmartNetSwitch.exe` and run it. Nothing opens; a colored icon appears
   in the notification area, next to the clock. Look under the `^` arrow if you do not see it.
2. Right-click the icon and choose **Install…** Windows asks for administrator permission once.
3. **Click the icon** to switch. Blue means Wi-Fi, green means Ethernet. Click again to go back.
4. Optional: open Start, find SmartNetSwitch, right-click it and choose **Pin to taskbar**. The pinned icon
   changes color with the adapter in use, and clicking it switches too.

It needs the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)
(`winget install Microsoft.DotNet.DesktopRuntime.11`). If it is missing, Windows offers to download it when
you run the file.

You can also skip step 2 and just run the file. Everything works the same, except that Windows asks for
administrator permission on every switch.

### What it does that the manual fix does not

- **It shows the truth.** The icon reflects the adapter Windows uses to reach the internet, not the setting
  you chose. It reads the routing decision directly and is notified of changes, so there is no polling.
- **It verifies every switch.** After changing the metric it confirms the route moved. If Windows did not
  follow, it tries a stronger metric, and if that fails it tells you why.
- **It moves open connections.** It drops the established connections of the adapter that lost, so downloads
  and apps reconnect over the new one. You can turn this off.
- **It repairs itself.** If something resets the metric, it re-applies your preference once, and shows an
  amber dot when the network still disagrees with you.
- **Both links stay up.** No adapter is disabled, so anything bound to the cable keeps working.

### The menu

Right-click the icon:

| Menu item | What it does |
|---|---|
| First line (gray) | The adapter in use right now, with its address and link speed. |
| **Use Wi-Fi** / **Use Ethernet** | Pick an adapter explicitly. The check mark is your preference. |
| **Also move connections that are already open** | When checked, a switch drops the open connections of the other adapter so they reconnect over the new one. Uncheck it to let them finish where they are. |
| **Start with Windows** | Run in the notification area after you sign in. |
| **Language** | Same as Windows, English or Español. |
| **Install…** / **Uninstall…** | See below. |
| **Exit** | Close the app. The adapter preference stays as it is. |

### What installing does

There is no separate installer: the program installs itself.

| Change | Where | Why |
|---|---|---|
| Copies the program | `C:\Program Files\SmartNetSwitch\SmartNetSwitch.exe` | A fixed place that only administrators can modify. The downloaded file is no longer needed. |
| Adds a shortcut | Start menu, named SmartNetSwitch | To launch it, click it to switch, and pin it to the taskbar. |
| Starts it with Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` | So the icon is always there. Can be turned off from the menu. |
| Registers two scheduled tasks | `SmartNetSwitch Wifi` and `SmartNetSwitch Cable` | They run the switch with administrator rights, so Windows does not ask for permission on every click. |

Settings, icons and a log are kept in `%LOCALAPPDATA%\SmartNetSwitch`.

To remove it, right-click the icon and choose **Uninstall…** It asks for confirmation and for administrator
permission, then removes the program, the shortcuts, the scheduled tasks and the settings, and returns the
Wi-Fi metric to automatic.

### What it does not do

- It does not combine both links for more speed. Windows uses one adapter at a time for the internet.
- Moving open connections covers IPv4 TCP only. IPv6 connections stay where they are until they end.
- With several Wi-Fi adapters, only the one that has a gateway is managed.
- A VPN or a virtual adapter with its own default route can win regardless of metrics. The icon turns purple
  when that happens, so at least you know.
- Group policy on a work PC can stop Windows from keeping Wi-Fi connected while a cable is plugged in.
  SmartNetSwitch cannot override that.
- The live pinned icon relies on undocumented taskbar behavior. It was verified on Windows 11 build 26300 and
  may differ on other builds; the icon next to the clock is always accurate.

So far it has been used on one PC, on Windows 11. Windows 10 should work but is untested. If it works or
fails on yours, [open an issue](../../issues) and say which adapters you have.

## Windows says "Windows protected your PC"

The file is not code-signed (signing certificates cost a yearly fee), so SmartScreen warns about it.
Click **More info → Run anyway**. To check that your download is the published one, compare its
SHA-256 hash with the one listed on the release page:

```powershell
Get-FileHash .\SmartNetSwitch.exe -Algorithm SHA256
```

## How it works

Only the Wi-Fi adapter's interface metric is changed, for IPv4 and IPv6. The Ethernet adapter is never
touched.

- **Use Wi-Fi:** the Wi-Fi metric is fixed at 5. If Windows still picks the cable, it is lowered to 1.
- **Use Ethernet:** the Wi-Fi metric goes back to automatic. If a fast Wi-Fi still wins, it gets a fixed
  metric worse than the cable's.

To find the adapter in use, the app connects a UDP socket to a public address and reads the local address
Windows assigned to it. A UDP connect sends no packets. Changes arrive through `NotifyRouteChange2`,
`NotifyIpInterfaceChange` and `NotifyUnicastIpAddressChange`.

Open connections are moved by deleting their entries with `SetTcpEntry`, only after the route is confirmed.

## Security

- The interface runs as a normal user. Only the switch itself runs elevated.
- Installed, the switch is run by the two scheduled tasks with the highest privileges of the installing
  user. They execute the copy in `Program Files`, which standard processes cannot modify.
- Any program running as you can start those tasks. All they can do is switch the preferred adapter and drop
  your open TCP connections.
- The elevated process reads its settings from your profile and writes nothing to disk. It reports back over
  a named pipe restricted to the current user.

## For developers

You don't need to build anything to use the app: the file on the [releases page](../../releases/latest) is
ready to run. To build from source, the only prerequisite is the
[.NET 11 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet publish src -c Release -o publish
```

This writes a single file, `publish\SmartNetSwitch.exe`.

- .NET 11, Windows Forms, no package dependencies.
- `SmartNetSwitch.exe wifi` and `SmartNetSwitch.exe cable` ask for an adapter; with no argument it toggles.
- `SmartNetSwitch.exe --status | Out-String` prints the adapters, their metrics and the one in use.
- `SmartNetSwitch.exe --install` and `--uninstall` do what the menu items do.
- `SmartNetSwitch.exe --apply Wifi|Cable [--keep]` is the elevated half; `--keep` leaves open connections alone.

## License

[MIT](LICENSE)
