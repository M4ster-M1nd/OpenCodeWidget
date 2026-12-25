#define Version "1.1.2"
#define Name "OpenCode Widget"
[Setup]
AppId=OpenCodeWidget.Desktop
AppName={#Name}
AppVersion={#Version}
AppPublisher=M4ster-M1nd
VersionInfoVersion={#Version}.0
DefaultDirName={localappdata}\Programs\OpenCodeWidget
DefaultGroupName={#Name}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
DisableProgramGroupPage=yes
DisableWelcomePage=no
AllowNoIcons=yes
SetupIconFile=..\assets\widget.ico
UninstallDisplayIcon={app}\Widget-Violet.ico
OutputBaseFilename=OpenCodeWidget-Setup-x64
Compression=lzma2/fast
SolidCompression=no
CloseApplications=no
ChangesAssociations=yes
SetupMutex=OpenCodeWidget.Setup

[Languages]
Name: ru; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
WelcomeLabel1=Установка OpenCode Widget
WelcomeLabel2=Виджет для Windows x64 с голосовым вводом и озвучкой ответов.%n%nДля общения нужен установленный OpenCode и настроенная модель. Распознавание Whisper входит в комплект. Hex можно подключить отдельно.%n%nПеред обновлением выберите «Выход» в меню виджета в трее. Настройки сохранятся.

[Tasks]
Name: desktopicon; Description: "Создать ярлык на рабочем столе"
Name: startup; Description: "Запускать при входе в Windows"; Flags: unchecked; Check: not AlreadyStarts

[Files]
Source: "{#Stage}\OpenCodeWidget.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\Widget-Violet.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\index.html"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\silk-bg.jpg"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\Microsoft.Web.WebView2.*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\licenses\*.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "{#Stage}\tools\whisper\Release\whisper-cli.exe"; DestDir: "{app}\tools\whisper\Release"; Flags: ignoreversion
Source: "{#Stage}\tools\whisper\Release\whisper.dll"; DestDir: "{app}\tools\whisper\Release"; Flags: ignoreversion
Source: "{#Stage}\tools\whisper\Release\ggml*.dll"; DestDir: "{app}\tools\whisper\Release"; Flags: ignoreversion
Source: "{#Stage}\models\ggml-small-q5_1.bin"; DestDir: "{app}\models"; Flags: ignoreversion nocompression
Source: "{#Stage}\models\ggml-tiny-q5_1.bin"; DestDir: "{app}\models"; Flags: ignoreversion nocompression
Source: "{#Stage}\MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy nocompression
Source: "{#Stage}\vc_redist.x64.exe"; Flags: dontcopy nocompression

[Icons]
Name: "{group}\{#Name}"; Filename: "{app}\OpenCodeWidget.exe"; IconFilename: "{app}\Widget-Violet.ico"; WorkingDir: "{app}"
Name: "{userdesktop}\{#Name}"; Filename: "{app}\OpenCodeWidget.exe"; IconFilename: "{app}\Widget-Violet.ico"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{userstartup}\{#Name}"; Filename: "{app}\OpenCodeWidget.exe"; IconFilename: "{app}\Widget-Violet.ico"; WorkingDir: "{app}"; Tasks: startup

[Run]
Filename: "{app}\OpenCodeWidget.exe"; Description: "Запустить OpenCode Widget"; Flags: nowait postinstall skipifsilent

[Code]
function AlreadyStarts: Boolean;
begin
  Result := FileExists(ExpandConstant('{userstartup}\OpenCode Widget.lnk'));
end;

function HasWebView: Boolean;
var Key, V: String;
begin
  Key := 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  Result := (RegQueryStringValue(HKLM32, Key, 'pv', V) or RegQueryStringValue(HKCU, Key, 'pv', V)) and (V <> '') and (V <> '0.0.0.0');
end;

function InstallRuntime(FileName, Args: String; var Restart: Boolean): Boolean;
var Code: Integer;
begin
  ExtractTemporaryFile(FileName);
  Result := Exec(ExpandConstant('{tmp}\') + FileName, Args, '', SW_SHOW, ewWaitUntilTerminated, Code);
  if Result and (Code = 3010) then Restart := True;
  Result := Result and ((Code = 0) or (Code = 3010));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Release, Installed: Cardinal;
begin
  if CheckForMutexes('OpenCodeWidget_SingleInstance_Mutex') and FileExists(ExpandConstant('{app}\OpenCodeWidget.exe')) then
    Result := 'Закройте виджет через меню в трее и повторите установку.'
  else if not RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) or (Release < 528040) then
    Result := 'Установите Microsoft .NET Framework 4.8 или новее: https://dotnet.microsoft.com/download/dotnet-framework/net48';
  if Result <> '' then Exit;
  if not HasWebView then begin
    if not InstallRuntime('MicrosoftEdgeWebview2Setup.exe', '/silent /install', NeedsRestart) or not HasWebView then begin
      Result := 'Не удалось установить Microsoft Edge WebView2 Runtime. Проверьте подключение к интернету.';
      Exit;
    end;
  end;
  if not RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) or (Installed <> 1) then
    if not InstallRuntime('vc_redist.x64.exe', '/install /passive /norestart', NeedsRestart) then
      Result := 'Для Whisper нужен Microsoft Visual C++ Redistributable x64. Установите его и повторите попытку.';
end;

function InitializeUninstall: Boolean;
begin
  Result := not CheckForMutexes('OpenCodeWidget_SingleInstance_Mutex');
  if not Result then MsgBox('Закройте OpenCode Widget через меню в трее.', mbInformation, MB_OK);
end;
