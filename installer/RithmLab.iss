#define AppVersion "1.0.1"

[Setup]
AppId={{84B01386-AD0C-4FA5-8BE6-2DA896C1113D}
AppName=Rithm Lab
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Rithm Lab
DefaultGroupName=Rithm Lab
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0
SetupIconFile=..\assets\RithmLab.ico
UninstallDisplayIcon={app}\RithmLab.exe
OutputDir=..\dist\installer
OutputBaseFilename=RithmLab-Setup-{#AppVersion}-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Criar um atalho na área de trabalho"; GroupDescription: "Atalhos adicionais:"; Flags: unchecked

[Files]
Source: "..\dist\installer-publish\RithmLab.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Rithm Lab"; Filename: "{app}\RithmLab.exe"; IconFilename: "{app}\RithmLab.exe"
Name: "{autodesktop}\Rithm Lab"; Filename: "{app}\RithmLab.exe"; IconFilename: "{app}\RithmLab.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\RithmLab.exe"; Description: "Iniciar Rithm Lab"; Flags: nowait postinstall skipifsilent
