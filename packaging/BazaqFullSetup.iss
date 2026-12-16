
#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif
#ifndef ExePath
  #define ExePath "..\artifacts\portable\Bazaq.exe"
#endif
#ifndef RuntimeExePath
  #define RuntimeExePath "..\artifacts\windowsdesktop-runtime-10.0-win-x64.exe"
#endif
#ifndef IconPath
  #define IconPath "..\Assets\Bazaq.ico"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{B4A9E3C1-7F28-4B10-9D62-5E1C8A0F3B42}
AppName=בזק (Bazaq)
AppVerName=בזק (Bazaq) v{#AppVersion}
AppVersion={#AppVersion}
AppPublisher=Tzadikvtovlo
AppPublisherURL=https://github.com/Tzadikvtovlo/Bazaq
AppSupportURL=https://github.com/Tzadikvtovlo/Bazaq/releases
DefaultDirName={autopf}\Bazaq
DefaultGroupName=בזק (Bazaq)
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=Bazaq-v{#AppVersion}-Full-Setup
SetupIconFile={#IconPath}
UninstallDisplayIcon={app}\Bazaq.exe
Uninstallable=not IsPortableMode
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64
AppMutex=Local\Bazaq_SingleInstance_Mutex
CloseApplications=force
RestartApplications=no

[Languages]
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Check: not IsPortableMode

[Files]
Source: "{#RuntimeExePath}"; DestName: "windowsdesktop-runtime-10.0-win-x64.exe"; Flags: dontcopy nocompression
Source: "{#ExePath}"; DestDir: "{app}"; DestName: "Bazaq.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\בזק (Bazaq)"; Filename: "{app}\Bazaq.exe"; Check: not IsPortableMode
Name: "{autodesktop}\בזק (Bazaq)"; Filename: "{app}\Bazaq.exe"; Tasks: desktopicon; Check: not IsPortableMode

[Run]
Filename: "{app}\Bazaq.exe"; Description: "הפעל את בזק (Bazaq) כעת"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModePage: TInputOptionWizardPage;
  LastModeIndex: Integer;

function IsPortableMode(): Boolean;
begin
  Result := (ModePage <> nil) and (ModePage.SelectedValueIndex = 1);
end;

function HasDotNet10DesktopRuntime(): Boolean;
var
  SubKeys: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetSubkeyNames(HKEY_LOCAL_MACHINE, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', SubKeys) then
  begin
    for I := 0 to GetArrayLength(SubKeys) - 1 do
    begin
      if Pos('10.', SubKeys[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
  RuntimePath: string;
begin
  Result := True;
  if HasDotNet10DesktopRuntime() then
    Exit;

  if MsgBox(
    'במחשב זה לא נמצא רכיב .NET 10 Desktop Runtime (x64) הנדרש להפעלת בזק.' + #13#10 +
    'האם להתקין את הרכיב כעת מתוך חבילה זו (ללא צורך בחיבור לאינטרנט) ולהמשיך לבחירת אופן השימוש בבזק?',
    mbConfirmation, MB_YESNO) <> IDYES then
  begin
    Result := False;
    Exit;
  end;

  ExtractTemporaryFile('windowsdesktop-runtime-10.0-win-x64.exe');
  RuntimePath := ExpandConstant('{tmp}\windowsdesktop-runtime-10.0-win-x64.exe');

  if not ShellExec('', RuntimePath, '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, ErrCode) then
  begin
    MsgBox('לא ניתן היה להפעיל את מתקין .NET 10 (קוד שגיאה ' + IntToStr(ErrCode) + ').', mbError, MB_OK);
    Result := False;
    Exit;
  end;

  if not HasDotNet10DesktopRuntime() then
  begin
    MsgBox('התקנת .NET 10 Desktop Runtime לא הושלמה (קוד ' + IntToStr(ErrCode) + ').' + #13#10 +
           'יש להשלים את ההתקנה ולאחר מכן להריץ שוב את קובץ ההתקנה.', mbError, MB_OK);
    Result := False;
  end;
end;

procedure InitializeWizard();
begin
  LastModeIndex := 0;
  ModePage := CreateInputOptionPage(
    wpWelcome,
    'בחירת אופן השימוש בבזק',
    'התקנה קבועה במחשב או יצירת קובץ נייד קליל',
    'רכיבי המערכת (.NET 10 Desktop Runtime) מוכנים. בחר כיצד תרצה להשתמש בבזק:',
    True, False);
  ModePage.Add('התקנה קבועה במחשב (מומלץ) — התקנה מסודרת עם קיצורי דרך ואפשרות הסרה מלוח הבקרה.');
  ModePage.Add('יצירת קובץ נייד קליל בלבד — שומר רק את Bazaq.exe (~360 KB) בתיקייה שתבחר, ללא התקנה במערכת.');
  ModePage.SelectedValueIndex := 0;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectDir then
  begin
    if ModePage.SelectedValueIndex <> LastModeIndex then
    begin
      LastModeIndex := ModePage.SelectedValueIndex;
      if IsPortableMode() then
        WizardForm.DirEdit.Text := ExpandConstant('{userdocs}\Bazaq')
      else
        WizardForm.DirEdit.Text := ExpandConstant('{autopf}\Bazaq');
    end;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (PageID = wpSelectTasks) and IsPortableMode() then
    Result := True;
end;

