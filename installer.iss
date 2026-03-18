[Setup]
AppName=ShaperPlanner
AppVersion=1.0
DefaultDirName={autopf}\ShaperPlanner
DefaultGroupName=ShaperPlanner
OutputBaseFilename=ShaperPlannerInstaller
Compression=lzma
SolidCompression=yes

[Files]
Source: "bin\Release\net8.0-windows\win-x64\publish\*"; DestDir: "{app}"; Flags: recursesubdirs

[Icons]
Name: "{group}\ShaperPlanner"; Filename: "{app}\ShaperPlanner.exe"
Name: "{commondesktop}\ShaperPlanner"; Filename: "{app}\ShaperPlanner.exe"

[Run]
Filename: "{app}\ShaperPlanner.exe"; Description: "Launch ShaperPlanner"; Flags: nowait postinstall skipifsilent