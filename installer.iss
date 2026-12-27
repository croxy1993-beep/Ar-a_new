#ifndef AppVer
  #define AppVer "1.3.0"
#endif
[Setup]
AppName=Aria
AppVersion={#AppVer}
DefaultDirName={autopf}\Aria
DefaultGroupName=Aria
OutputDir=installer
OutputBaseFilename=Aria-Setup
SetupIconFile=Assets\aria.ico
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
CloseApplications=yes

[Files]
Source: "out\Aria.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Aria"; Filename: "{app}\Aria.exe"
Name: "{autodesktop}\Aria"; Filename: "{app}\Aria.exe"

[InstallDelete]
; Eski ayrı sunucu paneli kısayolu kaldırıldı: yönetim artık uygulamanın içinde.
Type: files; Name: "{group}\Aria Sunucu Paneli.lnk"

[Registry]
; Kaldırırken otomatik başlatma kaydı silinir (kurulumda bir şey yazılmaz).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "AriaServer"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Aria"; Flags: uninsdeletevalue

[Code]
// Güncellerken ya da yeniden kurarken arka plandaki sunucu süreci dosyayı kilitlemesin.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Aria.exe /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Aria.exe /F"; Flags: runhidden; RunOnceId: "StopAria"

[Run]
Filename: "{app}\Aria.exe"; Description: "Aria'yı başlat"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Aria.exe"; Flags: nowait skipifnotsilent
