<div align="center">

<img src="docs/assets/icon/qisland-256.png" width="96" alt="Qisland icon">

# Qisland

**A lightweight, native Dynamic Island for Windows, built for developers and students.**

![version](https://img.shields.io/badge/version-5.4.0-ff9f0a?style=flat-square)
![platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0a84ff?style=flat-square)
![.NET](https://img.shields.io/badge/.NET%208-WPF-512bd4?style=flat-square)
![license](https://img.shields.io/github/license/Qiuizi/Qisland?style=flat-square&color=30d158)

[Download latest](https://github.com/Qiuizi/Qisland/releases/latest) · [5.0 trailer](https://qiuizi.github.io/Qisland/#film) · [Website](https://qiuizi.github.io/Qisland/) · [Changelog (Chinese)](CHANGELOG.md) · [中文](README.md)

<img src="docs/media/qisland-4.3-hero.png" width="860" alt="Qisland 4.3: collapsed lyrics capsule, album-tinted music card, Codex approval card, AI usage page (demo data)">

</div>

---

Qisland turns a small capsule at the top of your screen into a status bar for the things you would otherwise switch windows to check: an agent waiting for approval, an AI quota running low, a verification code that just arrived, a mouse about to die, a deadline coming up. It shows the time when idle, expands when something happens, and folds back when it's done. Native .NET 8 / WPF with no browser engine; the framework-dependent ZIP is about 10 MB, and everything runs locally.

> The UI is in Chinese for now. Most labels are short and the screenshots below show what each card looks like.


## What's new in 5.4.0

- **M3 synthetic stress boundaries:** After clearing history, the app retains no strong references to `BitmapSource`, `ClipItem` or encode `Task` objects (50/50 unreachable after GC in an isolated diagnostic probe). Without forced GC, however, the last 2 unfinalized 4K WPF bitmaps (~63.3 MiB) can still linger during idle rest: they count toward private committed bytes in the old `BitmapSource.Create` fixture (which exceeded +50 MiB in repro runs) and toward `MEM_MAPPED` / Working Set (~+57–62 MiB) in the memory-section fixture. Real system-clipboard memory limits remain pending dedicated-environment testing; this release does not claim all memory leaks are eliminated.
- **Memory and clipboard stability:** The 4K image encode queue keeps at most one encoding and one pending item with a bounded cache. Low-memory pauses discard unusable history entries and allow retrying the same image. Clearing history invalidates queued or debounced clipboard reads, so old entries cannot reappear or overwrite newer clipboard content. Idle and animation cleanup is reduced, but this is not a claim that every memory leak is eliminated.
- **Portable start-on-login (standalone portable build only):** Optionally creates a Startup-folder shortcut for the current copy, off by default. It verifies the config/instance identity, shows "needs verification" and blocks automatic launch on conflicts or corruption, and re-checks the entry before repairing a moved path. Rollback only restores a verified snapshot and never overwrites another copy or the installed build's startup entry.
- **Broader auto-hide:** Compatible-mode defaults are unchanged (hide on split windows; do not hide on ordinary maximized, near-fullscreen or small-window occlusion by default). Smart and strict modes add maximized, near-fullscreen, small-window occlusion, top-edge hover, volume/brightness/lock OSD and notification wake controls, while keeping manual hide, app lists, hotkey priority and multi-monitor settings. Strict mode blocks accidental wake-ups.

[Release notes (Chinese)](https://github.com/Qiuizi/Qisland/releases/tag/v5.4.0) · [SHA-256 checksums](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/SHA256SUMS-5.4.0.txt)

## Highlights

- **Four tools in place:** Park a window with a shortcut and click its icon to bring it back; drop text into a two-line teleprompter; adjust one app's volume; or turn a dropped link or short text into a locally generated QR code.
- **Feedback note:** Right-click to write a short note in the island. Nothing is sent automatically; opening the email draft adds no logs, screenshots or device details.
- **Approve Codex / DeepSeek Harness commands on the island.** Click Allow or Deny right on the island; if you don't click within 100 seconds, the request goes back to the terminal. Nothing is ever approved by default. Claude Code only shows a "waiting for you" notice — it cannot be approved from the island.
- **AI coding-tool usage rings** (new in 4.3, off by default). Besides Codex and Doubao, Qisland can read usage percentages for Claude Code, Cursor, Gemini CLI and Kimi Code from the tokens those tools already store locally, alert at 70% / 90%, and optionally show the tightest quota as a ring on the collapsed capsule. These usage endpoints are undocumented; if nothing can be read, nothing is shown. The four tools above are parsed and self-tested against their response formats but have **not yet been verified with real subscription accounts**.
- **Email verification codes** (new in 4.3, off by default). Read-only IMAP (QQ, 163, 126, Gmail, iCloud or a custom server): codes in new mail pop up on the island for one-click copy. Nothing is marked as read, moved or deleted; the app password lives in Windows Credential Manager. So far only tested against a mock IMAP server.
- **Peripheral battery** (new in 4.3). Bluetooth mice, keyboards, controllers and headphones, with alerts at 20% / 10%. Devices whose battery can't be read are hidden.
- **Album-tinted music card** (new in 4.3). A soft glow in the cover's main color behind the card and a matching progress bar, clamped so it never gets garish or hurts text contrast; directional transitions when you skip; word-by-word lyric highlighting when the lyrics carry per-word timing (KuGou local cache, enhanced LRC).
- **Offline city search for weather in China.** Chinese cities are matched from a built-in offline table; overseas cities and forecasts use Open-Meteo, no API key required.
- **Click-through lock.** `Ctrl+Alt+Shift+Q` makes the whole island ignore the mouse, so clicks and scrolling reach the window below; notifications still show.
- **Hide per app.** The island steps aside while listed apps are in the foreground, optionally only when they actually cover it. Fullscreen games and videos already hide it automatically.
- **Hide from screenshots and recordings** (off by default). The island stays visible to you but doesn't appear in screenshots, recordings or screen sharing.
- **Local push API.** One `curl` to `http://127.0.0.1:9840` puts build progress or script results on the island. Listens on localhost only.

## New in 5.1: WorkBuddy silent daily check-in

- **Works with WorkBuddy closed**: bind your Tencent account once on the login page; afterward, whenever Qisland is running and online, it checks in daily in the background with **WorkBuddy completely closed** (no daily reopen or re-login needed; on expiry it prompts you to reconnect instead of falling back to desktop OCR).
- **Settings path & default-off**: open **Settings → Integrations (`接入其他软件`) → WorkBuddy 每日签到 → 静默后台**, enable the toggles as needed, and bind your account; default schedule is **09:00 Beijing Time** (configurable). Off by default on both fresh installs and upgrades from 5.0 — Qisland never binds or claims on your behalf without opt-in.
- **Encryption & desktop fallback**: supports China personal accounts (`codebuddy.cn`, blocks global `workbuddy.ai`), encrypts tokens locally with current-user Windows DPAPI (`%APPDATA%\Qisland\workbuddy-auth.bin`, never logged, disconnect anytime), and prevents duplicate claims via an exclusive file lock and pending-verification state. The "Desktop window" mode remains on the same page with bundled MIT scripts in `integrations/workbuddy-checkin/`; see [docs/workbuddy-daily-checkin.md](docs/workbuddy-daily-checkin.md) (Chinese).
- **Verified boundary**: live OAuth binding and remote status check returning 100 points already claimed today with 0 duplicate submissions are verified on a real account (today's actual claim was done via desktop mode); first cross-day scheduled silent claim is still pending live verification.

## New in 5.0: DIY, plugins and an installer

See the [changelog](CHANGELOG.md) (Chinese) for details.

<p align="center">
  <a href="https://qiuizi.github.io/Qisland/#film"><img src="docs/media/qisland-v5-poster.jpg" width="860" alt="Qisland 5.0 trailer (52 seconds, demo data)"></a>
</p>

[Watch the 5.0 trailer on the website](https://qiuizi.github.io/Qisland/#film).

- **No-code DIY**: open Settings → Hints & Display (`提示与显示`) → Layout & DIY (`布局与 DIY`) to drag-arrange the collapsed capsule (idle and music layouts) and the widget page, with a live preview. `theme.json` theme packs only need the fields you want to change and are validated on import (colors, contrast, ranges); three official themes are included. Up to 12 quick-action buttons on the widget page.
- **Two plugin tiers**: L2 safe cards are a single `plugin.json` and run no code — Qisland makes the requests itself, only to at most 3 declared public https domains. L3 advanced plugins keep the old process-plugin format: they run a local program with no sandbox and need a separate confirmation. If an update asks for more permissions the plugin is paused until you confirm again. Spec: [plugins/README.md](plugins/README.md).
- **Plugin market**: an offline snapshot catalog of the 6 official plugins, 4 starter cards, and 3 themes (see [plugins/snapshot](plugins/snapshot/README.md)) with one-click install / apply / uninstall. Online indices and the revocation list must pass an Ed25519 signature check against the public key built into the app; revoked plugins are disabled with the reason shown. You can add third-party sources, always labelled "third-party · unverified". The standalone plugin registry, templates, submission forms, and review workflows live in `Qiuizi/qisland-plugins`.
- **Installer**: alongside the two zips, a `Qisland-<version>-Setup.exe` (Inno Setup, English and Chinese UI) that needs no admin rights, installs to `%LOCALAPPDATA%\Programs\Qisland` by default, offers a desktop shortcut and start-on-login, and keeps your settings on uninstall unless you choose otherwise.

Known limitations: until `Qiuizi/qisland-plugins` is published online, the market shows the built-in offline snapshot catalog by default; the 6 official plugins have only been tested with offline sample data, not run against the real APIs for long; installing / upgrading / uninstalling with Setup.exe, drag-and-drop arranging and the import dialogs have not all been clicked through by hand yet. Please open an issue if something breaks.

## Screenshots

All screenshots are rendered by the app's own `--snapshot` mode with demo data — no real accounts or messages.

| Collapsed | Expanded |
|---|---|
| <img src="docs/assets/shots/4.3.0/13-lyrics-compact.png" width="380" alt="Lyrics capsule"><br><br><img src="docs/assets/shots/4.3.0/02-compact.png" width="380" alt="Agent request waiting"><br><br><img src="docs/assets/shots/4.3.0/10-class-compact.png" width="300" alt="Class in progress"> | <img src="docs/assets/shots/4.3.0/14-lyrics-home.png" width="420" alt="Album-tinted music card with lyrics"> |
| **Codex approval and quota** | **AI usage page** |
| <img src="docs/assets/shots/4.3.0/17-codex-approval.png" width="420" alt="Codex approval card"> | <img src="docs/assets/shots/4.3.0/19-ai-usage.png" width="420" alt="AI usage (demo data)"> |

## More

**For students** — class schedule (`.ics`) with reminders and progress; read-only homework deadlines from Yuketang / Chaoxing after QR login (24 / 3 / 1 h reminders); calendar subscriptions (Outlook, Google, Feishu, DingTalk) with one-click meeting links.

**For developers** — an "AI" page that tracks Claude Code, Codex, DeepSeek Harness, Gemini CLI, Cursor, Qwen Code, OpenCode sessions; opt-in integrations that explain exactly which file they change, back it up first and can be undone from the change ledger; selection translation (`Ctrl+Alt+T`) and ask-AI (`Ctrl+Alt+K`) with no key by default or your own key / local Ollama.

**Everyday** — mic / camera in-use dots; call duration for WeChat, QQ, Tencent Meeting, DingTalk, Feishu, Teams, Zoom; music via the system media controls (cover, progress, lyrics, skip); weather, hydration / sitting reminders, to-dos, clipboard, countdowns, file shelf; optional CPU / memory / network on the collapsed capsule. Choose from dark, white, frosted glass and liquid glass themes. Liquid glass has a Glass Background (`玻璃背景`) option for system blur, screenshot blur or no blur. Dock to the top, left or right, or turn on minimal mode to leave a short line when idle.

## Privacy

- Everything stays on your machine. No server, no uploads, no telemetry.
- WeChat message contents are never read — only the fact that a message arrived.
- No passwords are stored. Yuketang / Chaoxing use QR login only, credentials are DPAPI-encrypted, homework is read-only (no auto sign-in, no auto-watching, no auto-answering).
- Verification codes and clipboard history live in memory only and are never logged.
- AI usage (off by default) only reads tokens the tools already saved locally; it never modifies or refreshes them, and never logs tokens or raw responses.
- Email codes (off by default) open the inbox read-only and never write mail content to disk.
- The local API listens on `127.0.0.1` only.
- Qisland never touches Claude Code's `~/.claude/settings.json`; you run the Claude hook script yourself.
- WorkBuddy check-in (off by default): only saves China personal account tokens (encrypted with current-user Windows DPAPI) after you manually click Bind; never logs tokens, never falls back to desktop popups, and can be disconnected anytime.

## Install

Windows 10 or 11 (x64). Pick one of the assets from the [latest release](https://github.com/Qiuizi/Qisland/releases/latest):

| File | For | Notes |
|---|---|---|
| `Qisland-5.4.0-full-x64.zip` | Most people | Bundles the .NET 8 runtime. Unzip and run `Qisland.exe`. About 87 MB |
| `Qisland-5.4.0-win-x64.zip` | You already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) | About 10 MB; this is the asset used by the official updater |
| `Qisland-5.4.0-Setup.exe` | You prefer a regular installer | New in 5.0. Bundles the runtime, no admin rights, installs to `%LOCALAPPDATA%\Programs\Qisland` by default. About 61 MB |
| `Qisland-5.4.0-portable-x64.zip` | Isolated standalone portable build | Requires the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). Extract to a writable folder; configuration and data live in `PortableData` next to `Qisland.exe`, isolated from the regular app data folder, and this package is not used by the official updater |

Extract a ZIP to a writable folder and run `Qisland.exe`. For a manual upgrade from 5.3.1 or earlier, quit the old copy, extract the new version to a new folder and keep the old folder. The official `win-x64` / `full-x64` ZIPs use the usual app data folder; only `portable-x64.zip` uses the `PortableData` folder next to the executable. Start-on-login is off by default in the standalone portable build and only manages its own Startup-folder shortcut; the regular build keeps its existing startup behavior. Both official ZIPs passed Windows 11 x64 regression checks; Setup is unsigned and has not been installed for testing, and in-app upgrades have not been tested end to end. See the [release notes](https://github.com/Qiuizi/Qisland/releases/tag/v5.4.0).

- Codex approval: open Settings → Integrations (`接入其他软件`) → Codex and turn on "approve Codex requests on the island", or run `scripts\install-codex-hooks.ps1`.
- DeepSeek Harness: install [integrations/dsh-qisland-bridge](integrations/dsh-qisland-bridge).
- Claude Code: run `scripts\install-claude-hooks.ps1` yourself (`scripts/qisland-push` inside WSL2). You'll get a "waiting for you" notice on the island, but approvals stay in the terminal.
- Doubao, Trae and WorkBuddy notifications work out of the box; for WorkBuddy silent daily check-in, opt in under Settings → Integrations (`接入其他软件`) → WorkBuddy 每日签到 → 静默后台.
- Uninstall: turn off start-on-login under Settings → General (`通用`) → Common (`常用`) (a scheduled task named Qisland), then delete the app folder and `%APPDATA%\Qisland\`. From 5.0, if you installed with Setup.exe, uninstall it from Windows Settings → Apps; it asks whether to remove your settings and data too.

## Tray controls

- Right-click the tray icon to open Quick Controls (`随手控制`). Use the quick switches for click-through, minimal mode and hiding from screen capture. The panel also has buttons for Appearance, Settings, Check for Updates and Quit. Double-click the tray icon with the left button to open Settings directly.
- In Quick Controls → Appearance (`外观`), preview the four themes, choose a dock position (top / left / right), and adjust minimal mode, the 12-hour clock, OLED burn-in protection and motion (Full / Follow system / Reduced). Layout & Widgets (`排布与组件…`) opens Layout & DIY in Settings.

## Island API

```bash
curl -X POST http://127.0.0.1:9840/v1/island/push \
  -d '{"id":"build","title":"Building","body":"step 3/5","progress":0.6,"type":"info","duration_seconds":30}'
curl -X DELETE http://127.0.0.1:9840/v1/island/push/build
```

See [docs/push-api.md](docs/push-api.md) for all fields and endpoints.

## Known limitations

- Resident memory is dominated by WPF rendering itself and is still being worked on; it varies a lot between machines.
- AI usage for Claude Code / Cursor / Gemini CLI / Kimi Code and email codes have not been verified with real accounts yet — feedback welcome.
- WorkBuddy silent check-in has been live-tested for OAuth binding and remote status verification (100 points already claimed today, 0 duplicate claims); first cross-day scheduled silent claim with no client process still awaits live verification.
- Battery levels depend on what Windows exposes over Bluetooth; some devices report nothing.
- Only tested on a handful of machines. Please open an [issue](https://github.com/Qiuizi/Qisland/issues) if something breaks.

## Build

```powershell
git clone https://github.com/Qiuizi/Qisland.git
cd Qisland
dotnet publish src\Qisland.App\Qisland.App.csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o app
dotnet run --project tests\Qisland.SelfTest
```

Run `scripts\release.ps1` to build both ZIPs, the SHA-256 list, and the installer with [Inno Setup 6](https://jrsoftware.org/isinfo.php). Each build goes into its own `releases/<version>/<build>/` directory. Use `-SkipInstaller` to omit Setup.exe or `-DryRun` to build locally.

## Credits

Started from [JudeKwong/WinIslands](https://github.com/JudeKwong/WinIslands) (MIT). Many v4 ideas (motion, weather, health, docking, system-composited glass) come from [Daozai](https://github.com/Renly1994/xiaotang-daozai) (MIT), reimplemented in C# / WPF. Interaction ideas also from [dynamic-island-4win](https://github.com/souverth/dynamic-island-4win) and [DynamicWin](https://github.com/FlorianButz/DynamicWin). MIT licensed — see [LICENSE](LICENSE) and [THIRD_PARTY.md](THIRD_PARTY.md).
