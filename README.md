# caffero TurboFox (Windows MVP)

A Windows desktop browser starter project using Microsoft Edge WebView2.

## Version 1.0
See CHANGELOG.md. To build, sign, test and publish, follow RELEASE.md.

## New in 0.15 (interface)
- New look: own tab strip (middle-click closes), icon toolbar, themed menus and dialogs, loading line
- Theme: follow Windows, light or dark; web pages are told the same preference
- Start page: shortcuts, recent pages (never in private tabs), name and background; generated locally
- View > Appearance and toolbar: choose and reorder toolbar buttons, including the address bar
- Animations are short and stop when turned off here or in Windows

## New in 0.14 (smart features)
- Reading view (F9) with Mozilla Readability: font size, light/sepia/dark, width. It runs without page scripts
- Translate with Google (sends the page address) or with AI (sends the article text)
- AI summary. Services: Claude with your API key, or an OpenAI-compatible server (a local one keeps text on your PC). Every send is confirmed; the key is encrypted with DPAPI
- Address bar suggestions from local history and bookmarks, Persian-aware; shortcuts g, d, b, w, yt, gh
- Downloads: optional folders by type, duplicate warning, search, download again, SHA-256, warning for program files
- Readability is Apache 2.0 licensed: see lib/Readability-LICENSE.md

## New in 0.13 (speed and memory)
- Restored and saved sessions load only the selected tab; the others load when opened
- Manage > Unload other tabs frees their memory; the engine is also asked to use less memory while the window is minimized
- Ad/tracker blocking asks the engine only about listed hosts (with more than 200 hosts it checks every request, as before)
- History, bookmarks, settings and session are serialized once per save, not on every change
- Same-site links are preloaded on hover (Settings; never in private tabs; applies from the next page load)
- Settings shows the cache size, clears it, and can clear it at startup above a limit
- Release builds are precompiled (ReadyToRun); the program accepts web addresses on the command line
- `tools\Measure-Browsers.ps1` compares load time, memory and CPU with Edge, Chrome and Firefox

### Measuring
Close other browsers, build the app, then run:

```powershell
powershell -ExecutionPolicy Bypass -File tools\Measure-Browsers.ps1 -TurboFoxPath publish\caffero-TurboFox.exe
```

It uses a local page and new empty profiles, so it measures startup and the engine, not your network, ad blocking or preloading.
For JavaScript speed, run https://browserbench.org/Speedometer3.1/ in each browser by hand.

## New in 0.12
- Install from ZIP, Chromium compatibility notes, suggested extension links
- Site-access limit for Manifest V3: rewrites a copy of the manifest and reinstalls. Other API permissions are not changed

## New in 0.11
- Named tab groups (title prefix), search of open tabs, named sessions
- Separate profiles (`--profile name`); they are not a security boundary between people
- Manual export/import of bookmarks and protection settings; this is not automatic sync

## New in 0.10
- With strict tracking on: a small third-party tracker list and removal of utm_/click-id parameters
- Selective clearing of browsing data, including backup copies. This is not forensic erasure
- DoH remains a Windows setting: WebView2 has no documented API for it

## New in 0.9 (stability)
- Atomic saves with a backup copy; damaged files are set aside, not overwritten
- History, downloads and session are written off the UI thread
- Normal tabs are restored after an unexpected close
- Page and engine crashes are handled; errors go to errors.log
- Tabs idle for 5 minutes are suspended; only one copy of the app can run

## New in 0.8 (release preparation)
- Moved to .NET 10 (.NET 8 is out of support)
- Installer: `build-installer.ps1` with Inno Setup; signing with `CTF_CERT_THUMBPRINT`
- Manual updater: set `UpdateManifestUrl` in Updater.cs; needs signed builds
- GitHub Actions workflow and TESTING.md checklist

## New in 0.7
- Camera, microphone and location: ask per site, review and reset
- HTTPS-only mode with a per-session exception
- Import your own dangerous-domain list (none is bundled); SmartScreen remains on
- Secure DNS setup steps (Windows setting)

## New in 0.6
- Separate extension manager with permission review before install
- WebView2 can enable, disable or remove an extension, not individual permissions
- Static compatibility report for Firefox .xpi packages (report only; Firefox add-ons are not installed)

## New in 0.5
- Downloads window (Ctrl+J): percent, speed, pause, resume, cancel, open, show in folder, delete
- Completed files are scanned with Microsoft Defender
- A download cannot be resumed after the app is closed

## New in 0.4
- Password vault encrypted with Windows DPAPI: add, generate, copy, delete, fill on the exact HTTPS host
- The vault does not protect against other programs running under the same Windows account, and cannot be moved to another PC by copying the file
- Passwords saved by WebView2's own autosave are separate and are not listed in the vault
- Secure DNS instructions (a Windows setting; the browser does not change DNS)

## New in 0.3
- Domain-based ad blocking with a small starter list; hosts-format lists can be imported
- Per-site ad blocking exception (View menu)
- Unpacked Chromium extensions: add, enable/disable, remove. Extension toolbar buttons and popups are not available
- Settings window, including clearing history, cookies and cache

## New in 0.2
- SmartScreen is no longer disabled; extra engine flags removed
- Strict tracking prevention (View menu); this is not a full ad blocker
- Reopen closed tab (Ctrl+Shift+T), normal tabs only
- Pop-ups open as tabs; ones not started by the user are blocked
- Private tabs use WebView2 InPrivate mode
- One shared WebView2 environment for all tabs

## Current MVP features
- Tabbed browsing (Ctrl+T, Ctrl+W)
- Google search/address bar (Ctrl+L)
- Back, forward, reload and home
- Bookmarks and browsing history stored locally
- Private tabs in InPrivate mode with password/autofill saving disabled
- Download handling through WebView2's normal download flow
- Zoom controls and a basic theme toggle
- Uses the installed WebView2 Runtime and its Chromium engine

## Important engine note
This is **not Firefox/Gecko** and does not include Firefox Sync, Firefox Add-ons compatibility, Mozilla's tracking-protection lists, or all Firefox internals. WebView2 is Chromium-based. This choice makes the Windows MVP easier to build and maintain. A true Gecko-based Windows browser would require a substantially different Mozilla-based build/integration project.

## Requirements
- Windows 10 or Windows 11, x64
- .NET 10 SDK
- Microsoft Edge WebView2 Runtime (Evergreen)

Install the WebView2 Runtime from Microsoft's official page:
https://developer.microsoft.com/microsoft-edge/webview2/

## Build
1. Install the .NET 10 SDK and WebView2 Runtime.
2. Extract this folder.
3. Double-click `build-release.bat`, or run:

```powershell
dotnet restore
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

4. Run `publish\caffero-TurboFox.exe`.

## Data locations
- Profile/cache: `%LOCALAPPDATA%\\caffero\\TurboFox\\Profile`
- Bookmarks/history: `%LOCALAPPDATA%\\caffero\\TurboFox\\`

Private tabs use WebView2 InPrivate mode. Downloaded files stay on disk.

## Keyboard shortcuts
- Ctrl+L: focus address bar
- Ctrl+T: new tab
- Ctrl+Shift+P: new private tab
- Ctrl+W: close current tab
- F5: reload
- Alt+Left / Alt+Right: back / forward

## Security and performance
- WebView2 uses Chromium's built-in sandboxing and security updates supplied by the installed WebView2 Runtime.
- Default caching is retained. The app does not disable cache or bypass certificate checks.
- No VPN, proxy, DNS-over-HTTPS provider, or full ad blocker is included. Built-in tracking prevention is set to Strict by default.
- Browser speed depends on the device, network, DNS resolver, and Google response time. The app cannot guarantee a multiple-fold speedup over Firefox or Chrome.
- This is an MVP starter, not a security-audited browser. Avoid using it for sensitive work until it has been reviewed and tested.

## Next engineering steps
For a production browser: add robust permission controls, certificate/error UX, per-site privacy controls, extension support, password manager integration, safe-browsing policy, crash recovery, update channel, installer/signing, accessibility testing, and automated security tests.
