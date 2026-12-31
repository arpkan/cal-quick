<div align="center">

<img src="assets/calquick.png" alt="CalQuick Icon" width="76" />

# CalQuick

**A lightweight, native Windows 11 floating Month calendar widget with natural-text quick-add, side-docked Day Agenda, 2-way Outlook.com + Google Calendar sync, and Public Holidays & `.ics` calendars without any sign-in.**

Built as a design-matched sibling app to [**AudioRoute**](https://github.com/arpkan/audio-route) and [**CamTune**](https://github.com/arpkan/cam-tune) with **C# + WPF on .NET 8** using direct **OAuth 2.0 PKCE + Microsoft Graph / Google Calendar v3 REST + RFC 5545 `.ics` engine + Windows DPAPI (`crypt32.dll`)** — zero third-party NuGet dependencies, compiled natively for both **ARM64** and **x64**.

[![Build & Release](https://github.com/arpkan/cal-quick/actions/workflows/build-and-release.yml/badge.svg)](https://github.com/arpkan/cal-quick/actions/workflows/build-and-release.yml)
[![Latest Release](https://img.shields.io/github/v/release/arpkan/cal-quick?label=release&color=0078d4)](https://github.com/arpkan/cal-quick/releases)
![Platform](https://img.shields.io/badge/Windows%2011-ARM64%20%7C%20x64-0078d4)
![Stack](https://img.shields.io/badge/.NET%208-C%23%20%2F%20WPF-512bd4)
[![License: MIT](https://img.shields.io/badge/license-MIT-2ea44f)](LICENSE)

</div>

---

## Preview

<p align="center">
  <img src="assets/calquick-agenda.png" alt="CalQuick Side-Docked Day Agenda with Public Holidays" width="660" />
  <br />
  <sub><strong>Side-Docked Day Agenda</strong> — Opens outward to the Left or Right at exact Month-card height without moving the calendar, featuring multi-calendar event deduplication, read-only <code>Holiday</code> tags, color-coded dots, and an amber upcoming-meeting alert pill</sub>
</p>

<table>
  <tr>
    <td align="center" width="50%">
      <img src="assets/calquick-quickadd.png" alt="CalQuick Live-Parsed Quick-Add Preview" width="320" />
      <br />
      <sub><strong>Live-Parsed Quick-Add</strong> — Type <code>Dentist 14:30 1h @both</code> to preview dual-calendar routing (read-only Holidays/ICS excluded automatically) &amp; 1-tap duration controls</sub>
    </td>
    <td align="center" width="50%">
      <img src="assets/calquick-holidays.png" alt="CalQuick Floating Holidays & ICS Popover" width="320" />
      <br />
      <sub><strong>Floating Overlay Popovers</strong> — 1-click Country Public Holidays, external <code>.ics</code> / <code>webcal://</code> URLs, and offline local <code>.ics</code> file imports without pushing Settings down</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="assets/calquick-light.png" alt="CalQuick Fluent Light Mode" width="320" />
      <br />
      <sub><strong>Light Mode Sync</strong> — Live Windows 11 theme sync, 7-day weekday-colored Today mini-tile, tabular dates &amp; 1-click calendar visibility filters</sub>
    </td>
    <td align="center" width="50%">
      <img src="assets/calquick-settings.png" alt="CalQuick Settings & Connected Calendars" width="320" />
      <br />
      <sub><strong>Settings &amp; Connected Calendars</strong> — Outlook.com + Google sign-in, read-only Holiday/ICS lock badges, floating 8-color dot picker, alert lead time &amp; per-monitor scaling</sub>
    </td>
  </tr>
</table>

---

## What It Solves

- **Instant Scheduling Without Opening a Heavy Calendar App:** Press **`Ctrl+Alt+K`** from anywhere, type a natural phrase like `Dentist 14:30 1h @both` or `Lunch tmr 11-1pm @google`, verify the floating live-parsed preview card, and press **Enter** — your event appears immediately with a `4.5 s` **Undo** message and syncs in parallel to all target calendars.
- **Compact, Fixed-Position Footprint:** At rest, CalQuick stays a sleek, always-on-top Month card (`~294 px` tall) with color-coded event dots. Clicking any date docks the **Day Agenda** outward to the Left or Right using atomic `SetWindowPos` anchoring (`ΔX = 0 px`), clicking the same date or the today tile again closes it, and every action inside **Settings** (`+ Outlook`, `+ Google`, `+ Holidays / ICS`, and the 8-color dot picker) opens as a **floating overlay popover with a click-away scrim** (`ΔY = 0 px`).
- **Unified Personal + Work + Holidays View, Offline-First:** Works out of the box with a built-in Local calendar, links multiple **Outlook.com** and **Google Calendar** accounts simultaneously with automatic multi-calendar deduplication and Windows DPAPI-encrypted tokens (`calquick-tokens.bin`), and adds **1-click Country Public Holidays** without any sign-in, external **`.ics` / `webcal://`** feeds, and offline **local `.ics` file imports** with strict read-only guardrails.

---

## Natural-Text Quick-Add Syntax

| Input Example | Parsed Result |
| --- | --- |
| `Dentist 14:30 1h @both` | Selected date, `14:30–15:30` (`1h`), posted to all connected calendars |
| `Lunch tmr 11-1pm @google` | Tomorrow, `11:00–13:00` (`2h`), routed to Google Calendar |
| `Dentist 15 Jan 3pm` / `Jan 15` / `15.01.` / `2027-01-15` | That date. Without a year, the next one |
| `Dentist 1/15 3pm` or `15/1 3pm` | Day and month in the order Windows uses |
| `Trip Jan 5-7` | One all-day event over 3 days |
| `Dentist next Monday 9am` | Monday of next week |
| `Lunch tomorrow at noon` / `Movie tonight at 9` | `12:00` tomorrow / `21:00` today |
| `Call mum in 2 hours` / `Pay rent in 3 days` | Counted from now |
| `Review 9:00 1h 30m` / `Dentist 14h30` | `09:00–10:30` / `14:30` |
| `Deploy Fri 23:00-01:00` | This coming Friday, `23:00–01:00` (`2h` overnight), default calendar |
| `Day off all day @all` | Selected date, All-day event across every connected calendar |
| `Review "Q1 2026" 20mins` | Quoted title preserved (`Review Q1 2026`), next half-hour slot, `20m` |
| `Pay $12.50` / `Release v1.05` | Currency and version decimals are never misparsed as clock times |
| `Dinner 3-4 people 7pm` | `19:00`; the plain number range stays in the title |
| `Buy sun cream` / `Lunch at 5 Guys` | Words that only look like days or times stay in the title |

Times are shown as `14:30` or `2:30pm`, following your Windows settings.

### Thai and German

Dates and times can also be typed in Thai (with or without spaces) and German. There is nothing to turn on, and nothing you type leaves your PC to be understood. Titles can be in any language.

| Input Example | Parsed Result |
| --- | --- |
| `นัดหมอพรุ่งนี้บ่ายสามโมงครึ่ง` | Tomorrow, `15:30` |
| `ประชุมวันศุกร์หน้า 9 โมงเช้า` | Friday of next week, `09:00` |
| `ประชุม 15 ม.ค. 2570 14.30 น.` / `15/1/2570` / `15/1/70` | 15 January 2027. Thai years are converted |
| `กินข้าว 2 ทุ่มครึ่ง` / `ขึ้นเครื่อง ตี 5` / `ประชุมเที่ยง` | `20:30` / `05:00` / `12:00` |
| `ประชุม 9-11 โมง` / `ประชุม 14:30 1 ชม.` | `09:00–11:00` / `14:30–15:30` |
| `เที่ยวเชียงใหม่ 5-7 ม.ค.` | One all-day event over 3 days |
| `ห้อง ๕ ประชุม ๑๔:๓๐` | `14:30`; Thai digits work, and `ห้อง ๕` stays in the title |

`1`–`6 โมง` without `เช้า` means the afternoon (`6 โมง` is `18:00`, `6 โมงเช้า` is `06:00`).

| Input Example | Parsed Result |
| --- | --- |
| `Zahnarzt morgen um 15 Uhr` / `Zahnarzt Montag Morgen 9 Uhr` | Tomorrow, `15:00` / Monday, `09:00` |
| `Zahnarzt 15. Januar 14:30` / `Fr 15.1. 9:00` | 15 January, the next one |
| `Essen Freitag 19-21 Uhr` / `Essen Freitagabend 8 Uhr` | Friday, `19:00–21:00` / `20:00` |
| `Kino heute halb 8` / `Kino morgen um halb neun` | `19:30` today / `08:30` tomorrow |
| `Meeting 10 Uhr 1,5 Stunden` / `Mama anrufen in 2 Stunden` | `10:00–11:30` / counted from now |
| `Urlaub vom 5. bis 7. Januar` / `Urlaub ganztägig` | One all-day event over 3 days / all day |

Without `Uhr`, `1` to `7` means the afternoon or evening: `um 3` is `15:00`, `halb 8` is `19:30`. Add `morgens` for the morning. `Mo 10:00` is read as Monday when Windows uses a German region; `Montag 10:00` and `Mo 10 Uhr` always are.

> **Interactive Overrides:** Click the floating card's **calendar pill** to cycle targets (`Outlook → Google → All`), **scroll wheel** over the time chip to nudge `±15m`, or click the time chip / `⋯` to open the inline duration strip & 4×2 quick start-time picker.

---

## Engineering Highlights

| Area | Implementation |
| --- | --- |
| **Zero-Dependency OAuth 2.0 PKCE + REST** | Custom `HttpListener` loopback OAuth 2.0 PKCE (`S256`, `prompt=select_account` for multi-account sign-in) supporting both **Microsoft Graph** (`/consumers/oauth2/v2.0` for personal Outlook.com) and **Google Calendar API v3** with full `nextPageToken` / `@odata.nextLink` pagination and multi-day all-day support — **zero NuGet packages**. |
| **RFC 5545 `.ics` Holidays & Feeds Engine** | Zero-dependency `IcsCalendarClient.cs` powering 1-click localized Country Public Holidays (Germany in German `de.german`, Thailand in Thai `th.th`, plus US, UK, Japan, Singapore), `https://` & `webcal://` URL subscriptions (6-hour refresh + offline cache), and local `.ics` file imports (`calquick-imports\`) with explicit UTF-8 decoding, line unfolding, text unescaping, exclusive `DTEND`, UTC/`TZID` conversion, `VALARM` filtering, and repeating events (`DAILY`, `WEEKLY`, `MONTHLY`, `YEARLY` with `INTERVAL`, `COUNT`, `UNTIL`, `BYDAY`, `BYMONTHDAY`, `BYMONTH`, `BYSETPOS`, `EXDATE`, `RDATE`, `RECURRENCE-ID`), worked out in the event's own time zone. |
| **Floating Settings Overlay Popovers** | Strict Z-ordered overlay layering inside `_monthCard` (Main → Quick-Add Preview → Click-Away Scrim & Floating Settings Popovers → Toast → Resize Grips) so connecting accounts, adding holidays/ICS, or picking dot colors never pushes Settings cards down (`ΔY = 0 px`). |
| **Windows DPAPI Encrypted Vault** | Direct `crypt32.dll` (`CryptProtectData` / `CryptUnprotectData`, CurrentUser scope) vault (`calquick-tokens.bin`) storing OAuth refresh/access tokens and optional Google Client Secret with atomic temp-file replacement — no plaintext secrets in `calquick-settings.json`. |
| **Resilient Offline-First Sync Engine** | Per-calendar `SemaphoreSlim` token-refresh locking, `Interlocked` sync guards, auth-vs-transient error classification (offline blips never falsely flag `NeedsReconnect`), and merge logic that preserves local, pending-upload, and transiently offline cached events. Deletes are sent only after the Undo time, are remembered if CalQuick closes, and are tried again when the provider can't be reached. Months outside the usual range (45 days back, 95 ahead) load when you open them. |
| **Natural-Text Schedule Parser** | Compiled & cached `Regex` parser handling quoted titles, `@alias` / `@both` / `@all` routing, calendar dates and date ranges, relative dates (`today`, `tonight`, `tmr`, weekdays, `in 3 days`), AM→PM and overnight time ranges, late-night rollover (`23:30–23:59 → next day 00:00`), and currency/version false-positive guards. |
| **Native ARM64 & x64 Single-File Builds** | Cross-compiles self-contained standalone executables for both `win-arm64` (`PE 0xAA64`, zero Prism emulation) and `win-x64` (`PE 0x8664`) via `build.ps1` and GitHub Actions CI/CD with automated `--selftest` verification and SHA-256 checksums. |
| **Windows 11 Suite Parity** | Shared Fluent Layered Glass app/header/tray icons, prominent responsive calendar numerals (`13.5–17.5 pt` scaling smoothly with card size), live Windows 11 Dark/Light theme sync (`AppsUseLightTheme`), **Start Minimized to Tray** / last-visibility restore, Win32 `GetCursorPos` + `SetWindowPos` 2-axis resizing (`340–760 px`), per-monitor scaling (`85%–160%`), multi-monitor physical-pixel restore, midnight date rollover, dual-state alert tray icon, and global hotkey (`Ctrl+Alt+K`). |

---

## Architecture

```mermaid
flowchart LR
    UI["MainWindow (WPF STA)<br/>Month Card · Sidecar Agenda · Quick-Add Card"]
    Parser["NaturalTimeParser<br/>Compiled Regex · Ranges · @alias Routing"]
    Sync["CalendarSyncService<br/>Deduplication · Pending Merge · Upcoming Alerts"]
    Cloud["REST + OAuth 2.0 PKCE + RFC 5545<br/>Outlook · Google · Holidays &amp; .ics Feeds"]
    Vault["TokenVault (Win32 DPAPI)<br/>Encrypted calquick-tokens.bin · Atomic Writes"]
    Sys["System Integration<br/>TrayIcon · Hotkey (Ctrl+Alt+K) · SettingsManager"]

    UI --> Parser
    UI <--> Sync
    Sync <--> Cloud
    Sync <--> Vault
    UI <--> Sys
```

---

## Quick Start

### Option 1: Download Prebuilt Executable (Zero Install)
Grab the latest standalone binary from [**GitHub Releases**](https://github.com/arpkan/cal-quick/releases):
- **`CalQuick-win-arm64.exe`** — Native Windows 11 ARM64 (Snapdragon / Copilot+ PCs)
- **`CalQuick-win-x64.exe`** — Native Windows 11 / 10 x64 (Intel / AMD)

Windows may say "Windows protected your PC", because the file is not code-signed yet. Click **More info**, then **Run anyway**.

Place `CalQuick.exe` in any writable folder and run it. Settings (`calquick-settings.json`), local cache (`calquick-cache.json`), DPAPI-encrypted OAuth tokens (`calquick-tokens.bin`), and imported `.ics` files (`calquick-imports\`) stay purely portable and collision-free beside the executable.

**Uninstall:** Turn off *Start with Windows* in Settings (if enabled), quit CalQuick from the tray icon, and delete `CalQuick.exe` and its portable `calquick-*` files/folders.

### Option 2: Build from Source
Requires [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows:

```powershell
# Build both win-arm64 and win-x64 single-file executables into dist\
.\build.ps1 -Arch all

# Or build a single target
.\build.ps1 -Arch arm64
.\build.ps1 -Arch x64

# Run the built-in self-test suite (parser, RFC 5545 .ics + UTF-8 DE/TH, DPAPI vault, sync merge, startup visibility, portable paths)
Start-Process .\dist\CalQuick-win-x64.exe -ArgumentList '--selftest' -Wait -PassThru
Get-Content "$env:TEMP\calquick-selftest.txt"
```

### Option 3: Run It Inside PopDeck
[**PopDeck**](https://github.com/arpkan/pop-deck) hosts the whole suite in one edge rail and drawer. Click **`+`** on its rail and install CalQuick from the Module Catalog, or drop `CalQuick.PopDeck.dll` from the [latest release](https://github.com/arpkan/cal-quick/releases/latest) into PopDeck's `modules\` folder.

### Connecting Calendars & Holidays
Open **Settings → Connected Calendars**:
- **Public Holidays & External `.ics` (no sign-in):** Click **`+ Holidays / ICS`** to add 1-click country public holidays, subscribe to any `https://` or `webcal://` `.ics` feed, or import a local `.ics` file offline.
- **Outlook.com (Personal):** Click **`+ Outlook`** and sign in with your personal Microsoft account in the browser. Work and school accounts are not supported. No setup needed in official releases from v1.12.0 on.
- **Google Calendar:** Click **`+ Google`** and sign in with your Google account in the browser. No setup needed in official releases from v1.12.0 on. Google has not reviewed CalQuick yet, so its page may say "Google hasn't verified this app": click **Advanced**, then **Go to CalQuick** to go on. Tick the calendar box on Google's page, or CalQuick can't see your events. See the [privacy policy](https://calquick.snap365.co/privacy/) for what CalQuick does with your data.

<details>
<summary><strong>Building from source, using an older release, or prefer your own app registration?</strong></summary>

Local builds and older releases may have no built-in sign-in keys. Open *Advanced: Custom Client ID* in the same popover and paste your own:

- **Outlook:** a Microsoft Entra / Azure Client ID (*Personal Microsoft accounts only*, Mobile & desktop platform redirect URI `http://localhost`, delegated permissions `offline_access`, `Calendars.ReadWrite`, `User.Read`).
- **Google:** a **Desktop app** OAuth 2.0 Client ID from Google Cloud Console, plus its Client Secret if you have one (encrypted at rest via Windows DPAPI).

</details>

**Not possible yet:** changing an event. Delete it and add it again, or change it in Outlook or Google Calendar.

> **Quick Controls:** Press **`Ctrl+Alt+K`** anywhere to show/hide CalQuick, **`Ctrl +` / `Ctrl -` / `Ctrl 0`** to scale per monitor, **scroll wheel** over the month header to step months, **scroll or drag with a finger** over the days to move week by week, **click** the month name to pick a month or year, **click** the colored weekday tile to jump to Today, or **double-click** the bottom/corner resize grip to reset height to Auto-fit.

---

## Project Structure & Documentation

```text
cal-quick/
├── CalQuick.csproj                         # .NET 8 WPF multi-RID project (win-arm64; win-x64)
├── CalQuick.Module.csproj                 # Same source, built as a PopDeck module
├── module/                                # CalQuickPopModule.cs: adapter for PopDeck
├── build.ps1                               # Native ARM64 / x64 single-file build script
├── .github/workflows/build-and-release.yml # Automated CI build, --selftest & GitHub Release + SHA-256
├── assets/                                 # Fluent Layered Glass app/tray icons & preview screenshots
├── src/
│   ├── App.cs                              # Single-instance mutex, wakeup event & --selftest
│   ├── CalendarSyncService.cs              # 2-way sync, deduplication, pending merge & upcoming alerts
│   ├── GoogleCalendarClient.cs             # Google Calendar API v3 paginated REST client
│   ├── OutlookCalendarClient.cs            # Microsoft Graph paginated REST client (Outlook.com)
│   ├── IcsCalendarClient.cs                # Zero-dependency RFC 5545 .ics parser & Holiday preset catalog
│   ├── OAuthLoopbackService.cs             # Localhost/127.0.0.1 PKCE (S256) OAuth loopback flow
│   ├── TokenVault.cs                       # Zero-dependency Windows DPAPI encrypted token/secret vault
│   ├── NaturalTimeParser.cs                # Live natural-text date/time/duration/@alias parser (read-only safe)
│   ├── HotkeyManager.cs                    # Win32 global hotkey (Ctrl+Alt+K show/hide)
│   ├── MainWindow.cs                       # Month card, side-docked drawer, Quick-Add & floating Settings popovers
│   ├── Models.cs                           # Calendar, event, draft & settings persistence models
│   ├── SettingsManager.cs                  # Atomic portable calquick-settings.json & Windows Startup key
│   ├── ThemePalette.cs                     # AudioRoute-unified Dark/Light palettes, scrim & color swatches
│   └── TrayIconManager.cs                  # Dual-state upcoming-alert tray icon & quick context menu
└── docs/
    ├── cal-quick-spec-v1.html              # Full architecture & UX specification
    └── cal-quick-ui-v1.html                # Interactive browser-based UI prototype
```

### Companion Apps
- [**PopDeck**](https://github.com/arpkan/pop-deck) (`Ctrl+Alt+D`) — Host app that shows all four widgets together in one edge rail and drawer, with pop-out windows and saved dashboard layouts.
- [**AudioRoute**](https://github.com/arpkan/audio-route) — Sibling Windows 11 floating widget for 1-tap system audio switching and isolated per-app speaker & mic routing.
- [**CamTune**](https://github.com/arpkan/cam-tune) — Sibling Windows 11 floating widget for live webcam control (focus, exposure, white balance, presets, auto-restore, and side-docked live preview).
- [**TimePulse**](https://github.com/arpkan/time-pulse) (`Ctrl+Alt+T`) — Sibling floating widget with 3 world clocks, live weather, and a color-scaled visual timer.

---

## Code Signing & Verification

Official release binaries are built automatically from tagged commits by public GitHub Actions workflows and are currently **unsigned**. On first run, Windows SmartScreen may show an *"Unknown publisher"* warning (choose *More info → Run anyway* only if you downloaded from the official releases page).

Every release from v1.12.0 on includes `SHA256SUMS.txt` and signed [GitHub Artifact Attestations](https://docs.github.com/en/actions/security-guides/using-artifact-attestations-to-establish-provenance-for-builds) (SLSA build provenance):

```powershell
# Verify build provenance with GitHub CLI
gh attestation verify CalQuick-win-x64.exe --repo arpkan/cal-quick
```

See [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) for verification details, release approval roles, and privacy policy.

---

## License

Released under the [MIT License](LICENSE).
