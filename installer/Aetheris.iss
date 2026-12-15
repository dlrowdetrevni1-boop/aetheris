#define AppName "Aetheris"
#define AppVersion "1.5.3"
#define AppPublisher "Aetheris"
#define AppExeName "Aetheris.exe"
#define PublishDir "..\dist"

[Setup]
AppId={{7D75D8B4-7E2D-4B9D-8F6B-6F7E65AA7E21}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Aetheris
DefaultGroupName={#AppName}
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
OutputDir=out-inno-1.5.3
OutputBaseFilename=Aetheris-Setup
SetupIconFile=..\app\Assets\aetheris.ico
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExeName}

[Files]
Source: "{#PublishDir}\Aetheris.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\dlrow-core.dll"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExeName}"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Executar o {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
function HasRequiredDesktopRuntime(): Boolean;
var
  ResultCode: Integer;
  OutputFile: string;
  DotnetPath: string;
  Content: AnsiString;
begin
  Result := False;
  OutputFile := ExpandConstant('{tmp}\dlrow-dotnet-runtimes.txt');
  DotnetPath := ExpandConstant('{commonpf}\dotnet\dotnet.exe');
  if not FileExists(DotnetPath) then
    DotnetPath := 'dotnet.exe';
  if Exec('cmd.exe', '/C ""' + DotnetPath + '" --list-runtimes > "' + OutputFile + '""', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    if (ResultCode = 0) and FileExists(OutputFile) and LoadStringFromFile(OutputFile, Content) then
      Result := Pos('Microsoft.WindowsDesktop.App 10.', Content) > 0;
  DeleteFile(OutputFile);
end;

function InitializeSetup(): Boolean;
var
  ResultCode: Integer;
begin
  Result := HasRequiredDesktopRuntime();
  if not Result then begin
    MsgBox('O .NET 10 Desktop Runtime (x64) é necessário para executar o Aetheris.' + #13#10#13#10 +
           'Clique em OK para abrir o download oficial da Microsoft e instale o runtime. Depois execute este Setup novamente.',
           mbInformation, MB_OK);
    ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
  end;
end;
