; === FCU 氢燃料电池控制器上位机 安装包脚本（第二品牌：深圳市氢矩新能源科技有限公司） ===
; 自 V2.0.6 起，第二品牌由众赢普惠改为氢矩。正式版仍是瑞达新能源（广州）有限公司（setup.iss）。
; 构建方式：先按瑞达源码发布正式版，再临时修改下面三处公司名，发布本包后立即还原为瑞达：
;   1. MainWindow.xaml.cs  CustomerCompanyName 常量 → 深圳市氢矩新能源科技有限公司
;   2. MainWindow.xaml     tbk_ApplicationName 默认 Text → 深圳市氢矩新能源科技有限公司
;   3. MainWindow.xaml     tbk_Copyright 默认 Text → 版权归深圳市氢矩新能源科技有限公司所有
; 然后执行：dotnet publish "FCU 氢燃料电池控/FCU 氢燃料电池控.csproj" -c Release -r win-x64 --self-contained -o publish_v2.0.6_qingju
; 还原三处公司名后，ISCC 本脚本。产物：Output\FCU氢燃料电池控制器_v2.0.6_氢矩.exe

#define MyAppName "FCU氢燃料电池控制器"
#define MyAppVersion "2.0.6"
#define MyAppPublisher "深圳市氢矩新能源科技有限公司"
#define MyAppExeName "FCU 氢燃料电池控.exe"
#define MyAppCopyright "Copyright (C) 2026 深圳市氢矩新能源科技有限公司"

[Setup]
; 与正式版同 AppId：同一台机器上交叉安装时按同一程序升级覆盖，
; 避免出现两个卸载项共用同一安装目录、卸载其一误删共享文件的问题
AppId={{B7E3F2A1-4D5C-6E8F-9A0B-1C2D3E4F5A6B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright={#MyAppCopyright}

; 安装目录（与正式版同目录，升级覆盖安装）
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}

; 输出设置
OutputDir=Output
OutputBaseFilename=FCU氢燃料电池控制器_v{#MyAppVersion}_氢矩
Compression=lzma2/ultra64
SolidCompression=yes

; 权限与架构
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64bitMode=x64compatible

; 界面
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"

; === 安装文件 ===
[Files]
; 自包含发布：氢矩品牌独立目录，不与正式版或旧的众赢普惠目录混用
Source: "publish_v2.0.6_qingju\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

; === 快捷方式 ===
[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

; === 安装完成后 ===
[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent

; === 卸载清理 ===
[UninstallDelete]
Type: filesandordirs; Name: "{app}"
