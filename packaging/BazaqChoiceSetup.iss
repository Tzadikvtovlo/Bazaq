#ifndef AppVersion
  #define AppVersion "1.4.7"
#endif
#ifndef ExePath
  #define ExePath "..\artifacts\portable\Bazaq.exe"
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
OutputBaseFilename=Bazaq-v{#AppVersion}-Setup
SetupIconFile={#IconPath}
UninstallDisplayIcon={app}\Bazaq.exe
Uninstallable=not IsPortableMode
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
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
begin
  Result := True;
  DotNetReadyOnInit := HasDotNet10DesktopRuntime();
  if not DotNetReadyOnInit then
  begin
    if MsgBox(
      'במחשב זה לא נמצא רכיב .NET 10 Desktop Runtime (x64) הנדרש להפעלת בזק.' + #13#10 + #13#10 +
      'אם אין לך אינטרנט, עדיף להוריד את חבילת ההתקנה המלאה (Full-Setup) שכוללת הכל.' + #13#10 +
      'האם לפתוח כעת את דף ההורדה של Microsoft עבור .NET 10 ולהמשיך?',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0', '', '', SW_SHOW, ewNoWait, ErrCode);
    end;
  end;
end;

procedure InitializeWizard();
var
  Subtitle: string;
begin
  LastModeIndex := 0;
  if DotNetReadyOnInit then
    Subtitle := 'הכל מוכן! בחרו איך תרצו להשתמש בבזק:'
  else
    Subtitle := 'שימו לב: יש להתקין גם את .NET 10 כדי להפעיל את התוכנה. בחרו אופן שמירה:';
  ModePage := CreateInputOptionPage(
    wpWelcome,
    'בחירת אופן השימוש בבזק',
    'התקנה קבועה במחשב או קובץ נייד קליל',
    Subtitle,
    True, False);
  ModePage.Add('התקנה קבועה במחשב (מומלץ) — התקנה מסודרת עם קיצורי דרך ואפשרות הסרה מלוח הבקרה.');
  ModePage.Add('קובץ נייד קליל בלבד — שומר רק את Bazaq.exe בתיקייה שתבחרו, ללא התקנה במערכת.');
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
