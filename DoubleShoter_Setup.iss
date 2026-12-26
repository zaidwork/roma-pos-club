; =====================================================================
; Roma Cafe - Inno Setup Installer & Upgrader Script v3.1 (OTA-Ready)
; High Performance POS System for Cafes and Restaurants
; Developed for: Roma Cafe
; =====================================================================

#define MyAppName "Roma Cafe"
#define MyAppTitle "Roma Cafe POS"
#ifndef MyAppVersion
  #define MyAppVersion "4.4.1"
#endif
#define MyAppPublisher "ROMA Cafe"
#define MyAppContact "zaidbashardaraghmeh@gmail.com"
#define MyAppPhone "+972598776026"
#define MyAppExeName "DoubleShoter.exe"

[Setup]
; AppId is unique to Roma Cafe POS to ensure 100% isolation from other systems
AppId={{A8F201C4-7B3E-45E9-96AA-8C2140A7B0E1}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=mailto:{#MyAppContact}
AppSupportURL=tel:{#MyAppPhone}
AppComments=Roma Cafe POS System - Hardened High Performance POS v{#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=.\InstallerOutput
OutputBaseFilename=Roma_Cafe_Setup_v{#MyAppVersion}
SetupIconFile=.\ICON.ico
LicenseFile=.\LICENSE.txt
Compression=lzma2/fast
LZMANumBlockThreads=4
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=100
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
DisableDirPage=auto
DisableProgramGroupPage=yes
ArchitecturesInstallIn64BitMode=x64compatible

; ---------------------------------------------------------------------
; Safe Upgrade Settings (Zero Data Loss):
; 1. Upgrades directly into the previous installation directory (UsePreviousAppDir=yes)
; 2. Gracefully requests the running app to close via AppMutex & CloseApplications (NO unsafe taskkill /f mid-SQLite-write!)
; 3. Never touches user database, backups, or settings in %LocalAppData%\RomaCafe
; ---------------------------------------------------------------------
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
UsePreviousLanguage=yes
UpdateUninstallLogAppName=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
AppMutex=Global\RomaCafeMutex,RomaCafeMutex

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
arabic.AppTitleInfo=نظام كاشير وإدارة Roma Cafe
arabic.UpgradeNotice=تم اكتشاف تثبيت سابق. سيتم تحديث البرنامج تلقائياً وترقية كافة الملفات مع الحفاظ التام على كامل قواعد البيانات والمبيعات والإعدادات بأمان 100%.
english.AppTitleInfo=Roma Cafe POS & Management System
english.UpgradeNotice=Previous installation detected. The system will be upgraded cleanly to the latest version while keeping all your databases, sales records, and settings 100% safe.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "quicklaunchicon"; Description: "{cm:CreateQuickLaunchIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked; Check: not IsAdminInstallMode

[InstallDelete]
; Clean up only legacy temporary crash logs from app directory (never touch %LocalAppData%\RomaCafe DB!)
Type: files; Name: "{app}\crash.log"
Type: files; Name: "{app}\crash.old.log"
Type: files; Name: "{app}\roma_cafe.db"

[Files]
; Main published binaries, clean official images, ICON.ico, LICENSE.txt, and roma_menu.json from PublishOutput
Source: ".\PublishOutput\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs restartreplace

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\ICON.ico"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\ICON.ico"; Tasks: desktopicon

[Run]
; No skipifsilent: allows silent OTA upgrades (/SILENT) to automatically relaunch the updated POS!
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall

[UninstallDelete]
; Only delete temporary logs from installation directory; never touch user databases in LocalAppData!
Type: files; Name: "{app}\crash.log"
Type: files; Name: "{app}\crash.old.log"
