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
  DotNetReadyOnInit: Boolean;

function IsPortableMode(): Boolean;
begin
  Result := (ModePage <> nil) and (ModePage.SelectedValueIndex = 1);
end;

function HasDotNet10VersionStrings(const Items: TArrayOfString): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(Items) - 1 do
  begin
    if Pos('10.', Items[I]) = 1 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function HasDotNet10InRegView(const RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    if HasDotNet10VersionStrings(Names) then
    begin
      Result := True;
      Exit;
    end;
  if RegGetSubkeyNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    if HasDotNet10VersionStrings(Names) then
    begin
      Result := True;
      Exit;
    end;
end;

function HasDotNet10SharedFolder(const FrameworkName: String): Boolean;
var
  BaseDir: string;
  FindRec: TFindRec;
begin
  Result := False;
  if IsWin64 then
    BaseDir := ExpandConstant('{commonpf64}\dotnet\shared\') + FrameworkName
  else
    BaseDir := ExpandConstant('{commonpf}\dotnet\shared\') + FrameworkName;

  if FindFirst(BaseDir + '\10.*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          if FileExists(BaseDir + '\' + FindRec.Name + '\' + FrameworkName + '.deps.json') then
          begin
            Result := True;
            Exit;
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function HasDotNet10DesktopRuntime(): Boolean;
begin
  Result :=
    HasDotNet10InRegView(HKLM32) or
    HasDotNet10InRegView(HKLM64) or
    (HasDotNet10SharedFolder('Microsoft.WindowsDesktop.App') and HasDotNet10SharedFolder('Microsoft.NETCore.App'));
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
  Choice: Integer;
  RuntimePath: string;
  Launched: Boolean;
begin
  Result := True;
  DotNetReadyOnInit := HasDotNet10DesktopRuntime();
  if DotNetReadyOnInit then
    Exit;

  Choice := MsgBox(
    'במחשב זה לא נמצא רכיב .NET 10 Desktop Runtime (x64) הנדרש להפעלת בזק.' + #13#10 + #13#10 +
    '• "כן" — התקן את הרכיב כעת מתוך חבילה זו (ללא אינטרנט) והמשך.' + #13#10 +
    '• "לא" — דלג על התקנת התלויות והמשך לבחירת קובץ נייד / התקנה.' + #13#10 +
    '• "ביטול" — צא מההתקנה.',
    mbConfirmation, MB_YESNOCANCEL);

  if Choice = IDCANCEL then
  begin
    Result := False;
    Exit;
  end;

  if Choice <> IDYES then
  begin
    Result := True;
    Exit;
  end;

  ExtractTemporaryFile('windowsdesktop-runtime-10.0-win-x64.exe');
  RuntimePath := ExpandConstant('{tmp}\windowsdesktop-runtime-10.0-win-x64.exe');

  Launched := ShellExec('', RuntimePath, '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, ErrCode);
  if (not Launched) and (ErrCode = 740) then
    Launched := ShellExec('runas', RuntimePath, '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, ErrCode);

  if not Launched then
  begin
    if MsgBox(
      'לא ניתן היה להפעיל את מתקין .NET 10 (קוד שגיאה ' + IntToStr(ErrCode) + ').' + #13#10 +
      'האם להמשיך בכל זאת לבחירת התקנה קבועה או יצירת קובץ נייד?',
      mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
    Exit;
  end;

  DotNetReadyOnInit := HasDotNet10DesktopRuntime() or (ErrCode = 0) or (ErrCode = 3010) or (ErrCode = 1638);
  if not DotNetReadyOnInit then
  begin
    if MsgBox(
      'התקנת .NET 10 Desktop Runtime לא הושלמה (קוד ' + IntToStr(ErrCode) + ').' + #13#10 +
      'האם להמשיך בכל זאת לבחירת התקנה קבועה או יצירת קובץ נייד?',
      mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
end;

procedure InitializeWizard();
var
  Subtitle: string;
begin
  LastModeIndex := 0;
  if DotNetReadyOnInit then
    Subtitle := 'רכיבי המערכת (.NET 10 Desktop Runtime) מוכנים. בחר כיצד תרצה להשתמש בבזק:'
  else
    Subtitle := 'התקנת .NET 10 דולגה (ניתן להתקין אותו בכל עת). בחר כיצד לשמור את בזק:';

  ModePage := CreateInputOptionPage(
    wpWelcome,
    'בחירת אופן השימוש בבזק',
    'התקנה קבועה במחשב או יצירת קובץ נייד קליל',
    Subtitle,
    True, False);
  ModePage.Add('התקנה קבועה במחשב (מומלץ) — התקנה מסודרת עם קיצורי דרך ואפשרות הסרה מלוח הבקרה.');
  ModePage.Add('יצירת קובץ נייד קליל בלבד — שומר רק את Bazaq.exe (~380 KB) בתיקייה שתבחר, ללא התקנה במערכת.');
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

