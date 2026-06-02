# Dimensions

The thing Windows forgot to ship: **right-click any window's title bar → send it to another virtual desktop.**

Windows 11 has virtual desktops, but the only way to move a window between them is to
open Task View and drag. Dimensions adds the gesture that should have been there all along.

![what it does](#) <!-- right-click a title bar, pick a desktop, the window goes there -->

## How it works

Dimensions runs quietly in the system tray. It installs a global low-level mouse hook and
watches for a **right-click that lands on a window's title bar (caption)**. When it sees one,
it suppresses Windows' own caption menu and pops up its own:

```
┌─ Move "Untitled - Notepad" to… ─┐
│ ✓ Desktop 1   (it's already here)│
│   Desktop 2                      │
│   Desktop 3                      │
├──────────────────────────────────┤
│ New desktop → move here          │
└──────────────────────────────────┘
```

Pick a desktop and the window jumps there. "New desktop → move here" creates a fresh
desktop and sends the window to it in one step.

The actual virtual-desktop plumbing is [MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop)
(`VirtualDesktop11-24H2.cs`), which wraps the undocumented `IVirtualDesktopManagerInternal`
COM interface and — crucially — can move windows owned by *other* processes, which
Microsoft's public API cannot.

## Build

No Visual Studio, .NET SDK, or other install required — it compiles with the .NET Framework
C# compiler that already ships in Windows:

```powershell
.\build.ps1
```

This produces `Dimensions.exe`. Run it (double-click or `.\Dimensions.exe`); a tray icon
appears. Right-click the tray icon → **Exit** to quit.

## Run at login (optional)

Drop a shortcut to `Dimensions.exe` into your Startup folder:

```powershell
$startup = [Environment]::GetFolderPath('Startup')
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut((Join-Path $startup 'Dimensions.lnk'))
$lnk.TargetPath = (Resolve-Path .\Dimensions.exe).Path
$lnk.Save()
```

## Windows version / build

The COM GUIDs for virtual desktops change between Windows builds. This project ships the
**24H2** wrapper (`VirtualDesktop11-24H2.cs`), which also covers 25H2 / build 26xxx.
If a future Windows update breaks it, grab the matching `VirtualDesktop*.cs` from
[MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop), drop it in, and
point `build.ps1` at the new file.

Validated on Windows 11 build **26200.6584**.

## Known limitations

- **Custom-drawn title bars** (Chrome, VS Code, and some other Electron/UWP apps) don't
  always report their caption as a standard title bar to Windows. Where they do report a
  drag region as caption (most do for empty toolbar space), the gesture works; where they
  report plain client area, it won't trigger. Standard Win32 title bars (Notepad, File
  Explorer, Office, most desktop apps) work.
- The popup is *our* menu shown at the cursor, not literally appended to Windows' native
  caption menu — integrating into the real one would require injecting a DLL into every
  process. Functionally identical, just our menu.
- Moving certain protected/elevated windows can fail silently or show a tray notification;
  run Dimensions elevated if you need to move admin windows.

## Files

| File | Purpose |
|---|---|
| `Dimensions.cs` | The app: tray icon, global mouse hook, caption hit-test, popup menu. |
| `VirtualDesktop11-24H2.cs` | MScholtes' virtual-desktop COM wrapper (the engine). |
| `build.ps1` | Compiles `Dimensions.exe` with the in-box C# compiler. |
| `VirtualDesktop.ico` | App / tray icon. |
