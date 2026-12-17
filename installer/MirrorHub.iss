; Inno Setup script for MirrorHub
;
; Prerequisites:
;   - Inno Setup 6+ (https://jrsoftware.org/isdl.php)
;   - `dotnet publish` has produced the single-file exe (build-release.ps1)
;   - scrcpy binaries staged under MirrorHub.App/Resources/scrcpy
;
; Code Signing:
;   Handled automatically by `build-installer.ps1 -Sign` / `Sign-File.ps1`.
;
; Build:
;   ISCC.exe installer\MirrorHub.iss
; Or run:
;   powershell -ExecutionPolicy Bypass -File .\build-installer.ps1

#define AppName        "MirrorHub Desktop"
#define AppPublisher   "MirrorHub"
#define AppURL         "https://github.com/ganeshsankar-v-tz/mirrorhub-desktop"
#define AppExeName     "MirrorHub.exe"
#ifndef AppVersion
  #define AppVersion   "0.1.0"
#endif

; Absolute paths relative to this .iss file.
; TargetFramework is passed in by build-installer.ps1 (read from the csproj) so
; a framework bump can't leave this pointing at a stale publish folder.
#ifndef TargetFramework
  #define TargetFramework "net8.0-windows10.0.19041.0"
#endif
#define SourceRoot     "..\MirrorHub.App\bin\Release\" + TargetFramework + "\win-x64\publish"
#define ScrcpyDir      "..\MirrorHub.App\Resources\scrcpy"
#define IconFile       "..\MirrorHub.App\Resources\mirrorhub.ico"
#define OutputDir      "..\dist"

[Setup]
AppId={{93373ACF-EB1B-4DB8-A016-639F78252BC4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
AllowNoIcons=yes
OutputDir={#OutputDir}
OutputBaseFilename=MirrorHubSetup-v{#AppVersion}
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
MinVersion=10.0.17763
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceRoot}\{#AppExeName}"; DestDir: "{app}";        Flags: ignoreversion
Source: "{#ScrcpyDir}\*";              DestDir: "{app}\Resources\scrcpy"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}";  Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent