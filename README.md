# claude-usage-tray

A Windows tray icon that shows how much of your Claude plan you have used. It is an unofficial tool, not affiliated with Anthropic.

![Panel with two rows, the 5-hour limit and the weekly limit, each with its reset time, percentage and a bar](docs/screenshots/main-view.png)

*The usage panel, with fictional sample data.*

![Window with the font, style and color of the icon, and a preview](docs/screenshots/customize-icon.png)

*Icon settings.*

## Features

- **Icon**: percentage of the 5-hour limit, of the weekly limit, or both in turn every 5 seconds: choose in **Icon shows** in the menu. A thin line under the number marks the weekly limit. The icon turns yellow from 75%, red from 90%, and gray when the value is unknown or could not be refreshed.
- **Hover**: a tooltip with each limit on one line and its reset on the next: the time left for the 5-hour limit, the date and time for the weekly limit.
- **Left click**: refreshes the usage and opens a panel with each limit, its reset time and a bar. Orange from 75%, red from 90%.
- **Animations**: when a value changes, the icon digits that change roll up or down and its color fades, and each bar glides to its new value. They follow the Windows "Animation effects" setting.
- **Notifications**: at 75% and 90%, once per period while the app runs.
- **Log**: `%LOCALAPPDATA%\claude-usage-tray\log.txt` notes each start, reading (with the Claude Code version that answered), update check and quit, one line each. Past 1 MB it becomes `log.old.txt`, so it never takes more than 2 MB. It holds the percentages and error messages, never a token, an account or the raw output of Claude Code, and it stays on this computer. **Open log** in the menu opens it.
- **Right click**: refresh, refresh interval (1 to 60 minutes, 5 by default), usage page, open log, start with Windows, panel zoom, limit shown in the icon, icon font and color, automatic updates, quit.
- **Updates**: one minute after start, then every 6 hours, the app checks the latest release of this repository. A newer version is downloaded, checked against the SHA-256 that GitHub computed for it, and installed in place under the same file name, then the app restarts and says so. Uncheck **Update automatically** in the menu to turn this off. Nothing is installed while a reading runs or the icon window is open.
- **Panel zoom**: 50% to 200%, 125% by default. With the panel open: Ctrl + plus, Ctrl + minus, Ctrl + wheel, and Ctrl + 0 for the default.

## Requirements

- Windows 10 or 11, 64-bit
- [Claude Code](https://code.claude.com/docs), signed in with a Claude plan: `claude auth login --claudeai`

The panel and icon use Anthropic Sans when it is installed, else Segoe UI. No font is included.

## Download

Get `claude-usage-tray-<tag>-windows.exe` from the Releases page of this repository. It needs no installation and no .NET runtime.

The executable is not signed, so Windows SmartScreen may show a warning on first launch. To check the file, compare the output of this command with the `.sha256` file of the release:

```powershell
Get-FileHash .\claude-usage-tray-<tag>-windows.exe -Algorithm SHA256
```

Windows may place the icon in the hidden area: open `^` next to the clock and drag the icon to the taskbar.

## How it works

The app asks Claude Code for the usage in the background, with its `get_usage` control request, which returns data rather than text and calls no model. If that fails, it runs the `/usage` command and reads its text. Claude Code asks Anthropic for the limits over the network. The app itself reads no credentials. For updates it also calls the public GitHub API, with no token and no personal data.

Automatic updates run whatever is published as a release of this repository: protect the GitHub account that owns it with two-factor authentication. The SHA-256 check guards against a damaged or altered download, not against a release published from a stolen account. Versions before 0.1.5 do not update themselves.

It uses the installed `claude.exe` first, then the one inside the Claude desktop app if the first one cannot answer. The log says which one answered and how.

`get_usage` is experimental, so either answer may change with a Claude Code update. Both were tested with Claude Code 2.1.292, 2.1.347 and 2.1.354. Limits that Anthropic adds appear without an update of this app. Only `src/UsageParser.cs` depends on these answers. In tests, Claude Code repeated its last answer for about a minute instead of asking Anthropic again. If the format is not recognized, the icon turns gray and the panel says so. When a reading fails, the panel and the tooltip show what Claude Code answered.

## Configuration

There are no environment variables to set. Settings are stored in `%LOCALAPPDATA%\claude-usage-tray\settings.json`. Diagnostic options: `--cli <path to claude.exe>` and `--timeout <seconds>`.

## Build and test

Requires the .NET SDK version given in `global.json`.

```powershell
dotnet run --project src
dotnet run --project tests
dotnet publish src -c Release -r win-x64 -o publish
```

Test options: `--live` (real reading), `--render <file.png>` (zoom and theme sheet), `--screenshots <folder>` (README images), `--icons <file.png>` (icon at each size).

Publishing a release on GitHub starts `.github/workflows/release.yml`, which builds the executable and adds it to the release with its checksum. It can also be started by hand from the Actions tab: the result is then a workflow artifact.

## Structure

- `src/`: application
- `tests/`: console test project
- `docs/screenshots/`: README images
- `.github/workflows/`: release workflow

## Uninstall

Uncheck **Start with Windows**, choose **Quit**, then delete the executable and `%LOCALAPPDATA%\claude-usage-tray`.

## License

[MIT](LICENSE)
