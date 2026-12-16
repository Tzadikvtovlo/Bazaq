#ifndef AppVersion
  #define AppVersion "1.2.0"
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
OutputBaseFilename=Bazaq-v{#AppVersion}-Setup-Lite
SetupIconFile={#IconPath}
UninstallDisplayIcon={app}\Bazaq.exe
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
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#ExePath}"; DestDir: "{app}"; DestName: "Bazaq.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\בזק (Bazaq)"; Filename: "{app}\Bazaq.exe"
Name: "{autodesktop}\בזק (Bazaq)"; Filename: "{app}\Bazaq.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Bazaq.exe"; Description: "הפעל את בזק (Bazaq) כעת"; Flags: nowait postinstall skipifsilent

[Code]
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
  if not HasDotNet10DesktopRuntime() then
  begin
    if MsgBox(
      'בזק דורשת .NET 10 Desktop Runtime (x64) כדי לפעול, ונראה שהוא אינו מותקן עדיין במחשב זה.' + #13#10 +
      'האם לפתוח את דף ההורדה הרשמי של Microsoft כעת (מומלץ) ולהמשיך בהתקנה?',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0', '', '', SW_SHOW, ewNoWait, ErrCode);
    end;
  end;
end;

