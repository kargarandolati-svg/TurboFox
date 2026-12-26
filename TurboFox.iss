#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{7C2B8E4A-5D1F-4F0B-9C3E-2A6F1D8B4E51}
AppName=caffero TurboFox
AppVersion={#AppVersion}
AppPublisher=caffero
DefaultDirName={autopf}\caffero TurboFox
DefaultGroupName=caffero TurboFox
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
AppMutex=caffero-TurboFox
SetupIconFile=..\assets\TurboFox.ico
#ifdef Signed
SignTool=ctfsign
SignedUninstaller=yes
#endif
UninstallDisplayIcon={app}\caffero-TurboFox.exe
OutputDir=..\dist
OutputBaseFilename=caffero-TurboFox-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\lib\Readability-LICENSE.md"; DestDir: "{app}"; Flags: ignoreversion

Source: "..\redist\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\caffero TurboFox"; Filename: "{app}\caffero-TurboFox.exe"
Name: "{autodesktop}\caffero TurboFox"; Filename: "{app}\caffero-TurboFox.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime…"; Check: not HasWebView2; Flags: waituntilterminated
Filename: "{app}\caffero-TurboFox.exe"; Description: "Start caffero TurboFox"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
function HasWebView2(): Boolean;
var v: String;
begin
  Result := (RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v) or
             RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', v))
            and (v <> '') and (v <> '0.0.0.0');
end;
