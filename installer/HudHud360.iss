; هدهد ٣٦٠ installer (Inno Setup 6.x). Saved as UTF-8 with BOM so Arabic text is read correctly. Built by scripts\publish.ps1, or manually:
;   ISCC.exe /DAppVersion=1.0.2 /DPublishDir=..\artifacts\publish\HudHud360 installer\HudHud360.iss
; Data policy: user data lives in %LocalAppData%\HudHud360 (outside {app}). Updates and uninstall NEVER delete it.
; No internet access, no telemetry, no auto-update, no license check.
; Update  = run a newer setup over the existing install (same AppId): files replaced, data untouched, agent restarted if installed.
; Repair  = run the same setup again: all program files are rewritten; data untouched.
; Uninstall removes program files and the optional agent service only; %LocalAppData%\HudHud360 is always kept.
; Optional local agent (Windows service HudHud360Agent): only installed when the user ticks the task (unchecked by default,
; requires administrative install mode). It stays idle until consent is also given inside the app.

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\HudHud360"
#endif
#define AppName "هدهد ٣٦٠"
#define AppExe "HudHud360.exe"
#define AgentExe "HudHud360.Agent.exe"
#define AgentService "HudHud360Agent"

[Setup]
; Keep AppId constant forever: it is how updates find the existing installation.
AppId={{CF159341-183A-4856-A2D5-FBEED5155576}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\HudHud360
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=HudHud360-{#AppVersion}-setup
SetupIconFile=..\src\HudHud360.App\Assets\HudHud360.ico
UninstallDisplayIcon={app}\{#AppExe}
; wizard artwork derived from the approved logo (branding/make_assets.py); 100% and 200% DPI variants
WizardImageFile=wizard-large.bmp,wizard-large-2x.bmp
WizardSmallImageFile=wizard-small.bmp,wizard-small-2x.bmp
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}

[Languages]
#if FileExists(AddBackslash(CompilerPath) + "Languages\Arabic.isl")
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
#else
; Arabic.isl is not shipped with this Inno Setup version: fall back to English wizard text.
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "إنشاء اختصار على سطح المكتب"; GroupDescription: "اختصارات:"
Name: "agent"; Description: "تثبيت الخدمة المحلية الاختيارية (نسخ احتياطي ومهام مجدولة أثناء إغلاق البرنامج، وتتطلب موافقتك داخل البرنامج أيضاً)"; GroupDescription: "اختياري:"; Flags: unchecked; Check: IsAdminInstallMode

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "portable.flag"
Source: "..\docs\User-Guide.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\docs\Ai-User-Guide.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\artifacts\ai-pack\*"; DestDir: "{app}\AiPack"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[InstallDelete]
; an installed copy must never run in portable mode
Type: files; Name: "{app}\portable.flag"
; shortcuts created by versions before 1.4.1 used the old spelling of the name
Type: files; Name: "{autoprograms}\هدهد 360.lnk"
Type: files; Name: "{autodesktop}\هدهد 360.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{sys}\sc.exe"; Parameters: "create {#AgentService} binPath= ""\""{app}\{#AgentExe}\"" --data \""{localappdata}\HudHud360\"""" start= demand DisplayName= ""{#AppName} — الخدمة المحلية"""; Flags: runhidden waituntilterminated; Tasks: agent; Check: not ServiceExists
Filename: "{sys}\sc.exe"; Parameters: "config {#AgentService} binPath= ""\""{app}\{#AgentExe}\"" --data \""{localappdata}\HudHud360\"""" start= demand DisplayName= ""{#AppName} — الخدمة المحلية"""; Flags: runhidden waituntilterminated; Tasks: agent; Check: ServiceExists
Filename: "{sys}\sc.exe"; Parameters: "description {#AgentService} ""خدمة {#AppName} الاختيارية: المهام المجدولة والنسخ الاحتياطي التلقائي. لا تعمل إلا بعد الموافقة عليها داخل البرنامج."""; Flags: runhidden waituntilterminated; Tasks: agent
Filename: "{sys}\sc.exe"; Parameters: "failure {#AgentService} reset= 86400 actions= restart/60000/restart/60000//"; Flags: runhidden waituntilterminated; Tasks: agent
Filename: "{sys}\sc.exe"; Parameters: "start {#AgentService}"; Flags: runhidden waituntilterminated; Tasks: agent; Check: ReadyForAgent
Filename: "{app}\{#AppExe}"; Description: "تشغيل {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "stop {#AgentService}"; Flags: runhidden waituntilterminated; RunOnceId: "StopAgent"
Filename: "{sys}\sc.exe"; Parameters: "delete {#AgentService}"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteAgent"

[Code]
function ServiceExists(): Boolean;
var Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), 'query {#AgentService}', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

{ update / repair: stop the agent so its files can be replaced; [Run] restarts it afterwards }
function ReadyForAgent: Boolean;
begin
  Result := ServiceExists and FileExists(ExpandConstant('{localappdata}\HudHud360\HudHud360.Platform.db'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Result := '';
  if ServiceExists() then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#AgentService}', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(1500);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    MsgBox('تمت إزالة البرنامج. بياناتك وأنظمتك ونسخك الاحتياطية لم تُحذف وما زالت في:' + #13#10 +
           ExpandConstant('{localappdata}\HudHud360') + #13#10#13#10 +
           'احذف هذا المجلد يدوياً فقط إذا كنت متأكداً أنك لا تحتاجها.', mbInformation, MB_OK);
end;
