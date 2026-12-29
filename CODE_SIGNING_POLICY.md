# Code Signing Policy — CalQuick

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## 1. Scope & Signed Artifacts

This policy applies to **CalQuick**, an open-source Windows 11 Month calendar, natural-text quick-add, and calendar sync desktop utility (part of the [SnapDeck](https://github.com/arpkan/snap-deck) suite).

- **Signed binaries:** Official tagged release builds (`v*.*.*`) produced automatically by public GitHub Actions CI workflows from this repository (`CalQuick-win-arm64.exe`, `CalQuick-win-x64.exe`, `CalQuick.Module-win-arm64.dll`, `CalQuick.Module-win-x64.dll`).
- **Not signed:** Local developer builds, pull-request preview builds, untagged commits, or third-party binaries not built from this repository's source tree.
- **Certificate publisher:** Signed binaries display **SignPath Foundation** as the digital signature publisher.

## 2. Team Roles & Release Approval

This project is maintained by a solo developer. Multi-Factor Authentication (MFA) is enforced on both GitHub and SignPath accounts.

| Role | Member | Responsibility |
|---|---|---|
| **Author / Committer** | `@arpkan` | Writes and commits open-source code to the public repository. |
| **Reviewer** | `@arpkan` | Reviews all changes and external pull requests before merging to `main`. |
| **Approver** | `@arpkan` | Verifies the tagged GitHub Actions build artifact and manually approves each signing request in SignPath before publication. |

## 3. Privacy Policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

- **No telemetry or analytics:** CalQuick collects zero usage metrics, crash reports, or personal data.
- **User-initiated calendar sync only:** Network requests occur only for calendars explicitly connected by the user—Microsoft Graph (`graph.microsoft.com` / `login.microsoftonline.com`) for Outlook.com, Google Calendar API (`www.googleapis.com` / `oauth2.googleapis.com`) for Google Calendar, and user-selected public holiday or `.ics` URLs.
- **Local storage & encryption:** Settings (`calquick-settings.json`), local cache (`calquick-cache.json`), and Windows DPAPI-encrypted OAuth tokens (`calquick-tokens.bin`) stay portably beside the executable and can be removed completely by deleting those files.

## 4. License & Clean Removal

- Licensed under the [MIT License](LICENSE).
- **Installation & Removal:** Standalone portable executable with no installer or background service. To uninstall cleanly, turn off *Start with Windows* in Settings (if enabled), quit the app from the tray, and delete `CalQuick.exe` and its portable `calquick-*` files/folders.
