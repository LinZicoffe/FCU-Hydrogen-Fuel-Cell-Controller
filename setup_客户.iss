; === FCU 氢燃料电池控制器上位机 安装包脚本（客户版） ===
; 公司名：瑞达新能源（广州）有限公司。界面不提供 0x0302 / 0x0303 标定，采样电阻固定 1.5mΩ。
; 构建：dotnet publish "FCU 氢燃料电池控/FCU 氢燃料电池控.csproj" -c Release -r win-x64 --self-contained -o publish_v2.0.6_customer
; 然后 ISCC 本脚本。产物：Output\K_FCU氢燃料电池控制器_v2.0.6.exe

#define MyAppName "FCU氢燃料电池控制器"
#define MyAppVersion "2.0.6"
#define MyAppPublisher "瑞达新能源（广州）有限公司"
#define MyAppExeName "FCU 氢燃料电池控.exe"
#define MyAppCopyright "Copyright (C) 2026 瑞达新能源（广州）有限公司"

[Setup]
AppId={{B7E3F2A1-4D5C-6E8F-9A0B-1C2D3E4F5A6B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright={#MyAppCopyright}

DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}

OutputDir=Output
OutputBaseFilename=K_FCU氢燃料电池控制器_v{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes

PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"

[Files]
Source: "publish_v2.0.6_customer\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
