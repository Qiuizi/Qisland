<div align="center">
  <img src="docs/assets/icon/qisland-256.png" width="80" alt="Qisland icon">
  <h1>Qisland</h1>
  <p>Music, schedules, and reminders in a small Windows desktop island.</p>
  <p><a href="https://github.com/Qiuizi/Qisland/releases/download/v5.3.0/Qisland-5.3.0-Windows-x64.tar.gz"><strong>Download 5.3.0 (Windows x64)</strong></a> · <a href="https://qiuizi.github.io/Qisland/">Website</a> · <a href="https://github.com/Qiuizi/Qisland/releases/tag/v5.3.0">Release notes</a> · <a href="README.md">简体中文</a></p>
</div>

## Get started

Use Windows 10 or 11 (x64) with the [.NET 8 **Desktop** Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0). Quit any running copy from the tray, extract the entire archive, and double-click `Qisland.exe` inside the extracted folder. Keep the DLLs beside it.

If File Explorer cannot extract the archive, run `tar -xf .\Qisland-5.3.0-Windows-x64.tar.gz` in PowerShell from the download folder. Updates are manual.

The portable package requires no installation or elevation. It does not register startup or perform automatic updates. It keeps separate settings in its own `PortableData` folder.

## What's new

- Smoother edges on scaled displays without changing the classic palette or animation. The island hides when tiled windows fully cover its monitor's work area. A gap or a single maximized window does not trigger this new rule.
- **Window parking:** enable it in settings, then press `Ctrl+Alt+Shift+P` to minimize the active window into the island. Click its icon to restore it.
- **Teleprompter:** drag in a longer passage and choose the teleprompter. It shows two lines and never turns on your camera.
- **Per-app volume:** open it from the media cover's speaker icon or the island's volume indicator. The system volume is unchanged by per-app adjustments.
- **QR handoff:** drag in an HTTP(S) link or short text to produce a local QR code. Closing it clears the code. Files still go to the file shelf and are not uploaded.

## Leave a note

Right-click the island or its tray icon and choose Feedback. The note lives inside the island. Only **Open mail draft** hands your text to the default mail app. Nothing is sent automatically; no logs, screenshots, or device details are attached.

## From source

C# / .NET 8 / WPF. Build on Windows with .NET SDK 8.0.424 or a later 8.0 patch:

```powershell
dotnet build src/Qisland.App/Qisland.App.csproj -c Release
.\scripts\Build-Portable.ps1
```

[Detailed guide and test scope](docs/Classic-5.3.0.md) · [Changelog](CHANGELOG.md) · [SHA-256 checksums](https://github.com/Qiuizi/Qisland/releases/download/v5.3.0/SHA256SUMS-5.3.0.txt) · [License](LICENSE)
