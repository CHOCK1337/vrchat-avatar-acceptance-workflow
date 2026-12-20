#ifndef TargetMode
  #error "TargetMode must be defined by build_installer.py"
#endif

#define AppIdFull "{{" + AppIdGuid + "}"

[Setup]
AppId={#AppIdFull}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=CHOCK1337 / assemble-vrchat-avatar contributors
AppPublisherURL=https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow
AppSupportURL=https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow
AppUpdatesURL=https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/releases
VersionInfoVersion={#VersionInfoVersion}
VersionInfoCompany=CHOCK1337 / assemble-vrchat-avatar contributors
VersionInfoDescription={#AppName} Windows x64 安装程序
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCopyright=MIT (own code); Qt 6 / PySide6 LGPL v3; UnityMCP-VRC CC BY-NC 4.0; see THIRD_PARTY_NOTICES.md
DefaultDirName={localappdata}\Programs\{#DefaultDirSuffix}
DefaultGroupName={#DefaultGroupName}
AllowNoIcons=yes
DisableDirPage=no
DisableProgramGroupPage=auto
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
ShowLanguageDialog=no
Compression={#Compression}
SolidCompression=yes
MergeDuplicateFiles=yes
LZMAUseSeparateProcess=yes
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
LicenseFile={#RepoRoot}\installer\assets\LICENSE_NOTICE_ZH.txt
InfoBeforeFile={#RepoRoot}\installer\assets\PREINSTALL_INFO_ZH.txt
SetupIconFile={#RepoRoot}\installer\assets\avatar_workbench.ico
WizardImageFile={#RepoRoot}\installer\assets\wizard_banner.bmp
WizardSmallImageFile={#RepoRoot}\installer\assets\wizard_small.bmp
WizardImageBackColor=$28211D
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\app\AvatarWorkbench.exe
UsePreviousAppDir=yes
CreateUninstallRegKey=RegisterInstallation
UsePreviousGroup=yes
UsePreviousTasks=yes
SetupLogging=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#RepoRoot}\installer\languages\ChineseSimplified.isl"

#if TargetMode == "unified"
[Types]
Name: "all"; Description: "全部三个版本（推荐）"
Name: "codex"; Description: "Codex 版"
Name: "dsh"; Description: "DSH 版"
Name: "antigravity"; Description: "Google Antigravity 版（预览版）"
Name: "custom"; Description: "自定义选择"; Flags: iscustom

[Components]
Name: "codex"; Description: "Codex 版 v{#CodexVersion}（含便携 Python/Node 与 UnityMCP-VRC）"; Types: codex all
Name: "dsh"; Description: "DSH 版 v{#DshVersion}（含便携 Python/Node 与 UnityMCP-VRC）"; Types: dsh all
Name: "antigravity"; Description: "Antigravity 版 v{#AntigravityVersion} 预览（Python/Node + UnityMCP-VRC）"; Types: antigravity all
#endif

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式（Avatar Workbench 桌面工作台）(&D)"; GroupDescription: "附加快捷方式："

[Files]
Source: "{#RepoRoot}\installer\assets\LICENSE_NOTICE_ZH.txt"; DestDir: "{app}"; DestName: "LICENSE_NOTICE.txt"; Flags: ignoreversion
Source: "{#RepoRoot}\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; DestName: "THIRD_PARTY_NOTICES.md"; Flags: ignoreversion
Source: "{#DesktopAppDir}\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs
#if TargetMode == "unified"
#include UnifiedFilesInc
#else
Source: "{#SingleStageDir}\*"; DestDir: "{app}\{#SingleEditionSubdir}"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif

[Icons]
#if TargetMode == "unified"
; Codex
Name: "{group}\Codex\接入 Unity 工程 (Setup)"; Filename: "{app}\Codex\Setup.cmd"; WorkingDir: "{app}\Codex"; Components: codex
Name: "{group}\Codex\检查连接状态 (Doctor)"; Filename: "{app}\Codex\Doctor.cmd"; WorkingDir: "{app}\Codex"; Components: codex
Name: "{group}\Codex\校验安装包完整性 (Verify-Package)"; Filename: "{app}\Codex\Verify-Package.cmd"; WorkingDir: "{app}\Codex"; Components: codex
Name: "{group}\Codex\回滚上次接入 (Rollback)"; Filename: "{app}\Codex\Rollback.cmd"; WorkingDir: "{app}\Codex"; Components: codex
Name: "{group}\Codex\开始使用说明"; Filename: "{app}\Codex\开始使用.txt"; WorkingDir: "{app}\Codex"; Components: codex
Name: "{group}\Codex\打开 Codex 目录"; Filename: "{app}\Codex"; Components: codex
; DSH (no Rollback.cmd in DSH edition)
Name: "{group}\DSH\接入 Unity 工程 (Setup)"; Filename: "{app}\DSH\Setup.cmd"; WorkingDir: "{app}\DSH"; Components: dsh
Name: "{group}\DSH\检查连接状态 (Doctor)"; Filename: "{app}\DSH\Doctor.cmd"; WorkingDir: "{app}\DSH"; Components: dsh
Name: "{group}\DSH\校验安装包完整性 (Verify-Package)"; Filename: "{app}\DSH\Verify-Package.cmd"; WorkingDir: "{app}\DSH"; Components: dsh
Name: "{group}\DSH\开始使用说明"; Filename: "{app}\DSH\开始使用.txt"; WorkingDir: "{app}\DSH"; Components: dsh
Name: "{group}\DSH\打开 DSH 目录"; Filename: "{app}\DSH"; Components: dsh
; Antigravity
Name: "{group}\Antigravity\接入 Unity 工程 (Setup)"; Filename: "{app}\Antigravity\Setup.cmd"; WorkingDir: "{app}\Antigravity"; Components: antigravity
Name: "{group}\Antigravity\检查连接状态 (Doctor)"; Filename: "{app}\Antigravity\Doctor.cmd"; WorkingDir: "{app}\Antigravity"; Components: antigravity
Name: "{group}\Antigravity\校验安装包完整性 (Verify-Package)"; Filename: "{app}\Antigravity\Verify-Package.cmd"; WorkingDir: "{app}\Antigravity"; Components: antigravity
Name: "{group}\Antigravity\回滚上次接入 (Rollback)"; Filename: "{app}\Antigravity\Rollback.cmd"; WorkingDir: "{app}\Antigravity"; Components: antigravity
Name: "{group}\Antigravity\开始使用说明"; Filename: "{app}\Antigravity\开始使用.txt"; WorkingDir: "{app}\Antigravity"; Components: antigravity
Name: "{group}\Antigravity\打开 Antigravity 目录"; Filename: "{app}\Antigravity"; Components: antigravity
; Top-level
Name: "{group}\Avatar Workbench"; Filename: "{app}\app\AvatarWorkbench.exe"; WorkingDir: "{app}"
Name: "{group}\打开安装目录"; Filename: "{app}"
Name: "{group}\第三方许可说明 (CC BY-NC 4.0 等)"; Filename: "{app}\LICENSE_NOTICE.txt"
Name: "{group}\卸载 Avatar Workbench"; Filename: "{uninstallexe}"
#else
Name: "{group}\Avatar Workbench"; Filename: "{app}\app\AvatarWorkbench.exe"; WorkingDir: "{app}"
Name: "{group}\接入 Unity 工程 (Setup)"; Filename: "{app}\{#SingleEditionSubdir}\Setup.cmd"; WorkingDir: "{app}\{#SingleEditionSubdir}"
Name: "{group}\检查连接状态 (Doctor)"; Filename: "{app}\{#SingleEditionSubdir}\Doctor.cmd"; WorkingDir: "{app}\{#SingleEditionSubdir}"
Name: "{group}\校验安装包完整性 (Verify-Package)"; Filename: "{app}\{#SingleEditionSubdir}\Verify-Package.cmd"; WorkingDir: "{app}\{#SingleEditionSubdir}"
  #if SingleEditionHasRollback == "1"
Name: "{group}\回滚上次接入 (Rollback)"; Filename: "{app}\{#SingleEditionSubdir}\Rollback.cmd"; WorkingDir: "{app}\{#SingleEditionSubdir}"
  #endif
Name: "{group}\开始使用说明"; Filename: "{app}\{#SingleEditionSubdir}\开始使用.txt"; WorkingDir: "{app}\{#SingleEditionSubdir}"
Name: "{group}\打开安装目录"; Filename: "{app}"
Name: "{group}\第三方许可说明 (CC BY-NC 4.0 等)"; Filename: "{app}\LICENSE_NOTICE.txt"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
#endif
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\app\AvatarWorkbench.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\app\AvatarWorkbench.exe"; WorkingDir: "{app}"; Description: "启动 Avatar Workbench 桌面工作台"; Flags: postinstall nowait skipifsilent
Filename: "{app}\app\AvatarWorkbench.exe"; WorkingDir: "{app}"; Flags: postinstall nowait skipifnotsilent; Check: ShouldLaunchAfterUpdate
#if TargetMode == "unified"
Filename: "{cmd}"; Parameters: "{code:GetSetupCmdParams|Codex}"; WorkingDir: "{app}\Codex"; Description: "接入 Unity 工程（Codex Setup.cmd，先关闭 Unity）"; Components: codex; Flags: postinstall nowait skipifsilent unchecked
Filename: "{app}\Codex\Verify-Package.cmd"; WorkingDir: "{app}\Codex"; Description: "校验完整性（Codex Verify-Package.cmd）"; Components: codex; Flags: postinstall nowait skipifsilent unchecked
Filename: "{cmd}"; Parameters: "{code:GetSetupCmdParams|DSH}"; WorkingDir: "{app}\DSH"; Description: "接入 Unity 工程（DSH Setup.cmd，先关闭 Unity）"; Components: dsh; Flags: postinstall nowait skipifsilent unchecked
Filename: "{app}\DSH\Verify-Package.cmd"; WorkingDir: "{app}\DSH"; Description: "校验完整性（DSH Verify-Package.cmd）"; Components: dsh; Flags: postinstall nowait skipifsilent unchecked
Filename: "{cmd}"; Parameters: "{code:GetSetupCmdParams|Antigravity}"; WorkingDir: "{app}\Antigravity"; Description: "接入 Unity 工程（Antigravity Setup.cmd，先关闭 Unity）"; Components: antigravity; Flags: postinstall nowait skipifsilent unchecked
Filename: "{app}\Antigravity\Verify-Package.cmd"; WorkingDir: "{app}\Antigravity"; Description: "校验完整性（Antigravity Verify-Package.cmd）"; Components: antigravity; Flags: postinstall nowait skipifsilent unchecked
#else
Filename: "{cmd}"; Parameters: "{code:GetSetupCmdParams|{#SingleEditionLabel}}"; WorkingDir: "{app}\{#SingleEditionSubdir}"; Description: "接入 Unity 工程（{#SingleEditionLabel} Setup.cmd，先关闭 Unity）"; Flags: postinstall nowait skipifsilent unchecked
Filename: "{app}\{#SingleEditionSubdir}\Verify-Package.cmd"; WorkingDir: "{app}\{#SingleEditionSubdir}"; Description: "校验完整性（{#SingleEditionLabel} Verify-Package.cmd）"; Flags: postinstall nowait skipifsilent unchecked
#endif

[Code]
var
  UnityProjectPage: TWizardPage;
  UnityProjectEdit: TNewEdit;
  UnityBrowseBtn: TNewButton;
  DeleteLocalData: Boolean;

function RegisterInstallation: Boolean;
begin
  Result := not (WizardSilent and (ExpandConstant('{param:AWISOLATED|0}') = '1'));
end;

function NormalizePath(const S: String): String;
var
  P: String;
begin
  P := Trim(S);
  StringChangeEx(P, '/', '\', True);
  if P <> '' then
    P := RemoveBackslashUnlessRoot(P);
  Result := Lowercase(P);
end;

function IsUnderOrEqual(const TargetNorm, BaseNorm: String): Boolean;
var
  BaseWithSlash: String;
begin
  Result := False;
  if (TargetNorm = '') or (BaseNorm = '') then
    Exit;
  if TargetNorm = BaseNorm then
  begin
    Result := True;
    Exit;
  end;
  if Copy(BaseNorm, Length(BaseNorm), 1) = '\' then
    BaseWithSlash := BaseNorm
  else
    BaseWithSlash := BaseNorm + '\';
  Result := Pos(BaseWithSlash, TargetNorm) = 1;
end;

function IsUnityProjectDir(const DirPath: String): Boolean;
var
  Root: String;
begin
  Root := Trim(DirPath);
  if Root = '' then
  begin
    Result := False;
    Exit;
  end;
  Root := AddBackslash(Root);
  Result := DirExists(Root + 'Assets') and FileExists(Root + 'ProjectSettings\ProjectVersion.txt');
end;

function HasCmdHazardousChars(const S: String): Boolean;
begin
  Result := (Pos('&', S) > 0) or (Pos('%', S) > 0) or (Pos('!', S) > 0) or
            (Pos('^', S) > 0) or (Pos(';', S) > 0);
end;

function CheckHardPathRules(const RawPath: String): String;
var
  CleanPath: String;
  NormPath: String;
  StorageDir: String;
  StorageNorm: String;
  PathLen: Integer;
begin
  Result := '';
  CleanPath := Trim(RawPath);
  if CleanPath = '' then
  begin
    Result := '安装路径不能为空。';
    Exit;
  end;

  CleanPath := RemoveBackslashUnlessRoot(CleanPath);
  NormPath := NormalizePath(CleanPath);
  StorageDir := ExpandConstant('{localappdata}\AvatarWorkbench');
  StorageNorm := NormalizePath(StorageDir);

  if IsUnderOrEqual(NormPath, StorageNorm) then
  begin
    Result := '安装路径不能位于 Unity 工作台的持久化数据目录（' + StorageDir +
              '）或其子目录中。' + #13#10 +
              '请改用独立目录，例如：' + ExpandConstant('{localappdata}\Programs\{#DefaultDirSuffix}') + '。';
    Exit;
  end;

  if IsUnityProjectDir(CleanPath) then
  begin
    Result := '安装路径不能是 Unity 工程目录（检测到 Assets\ 与 ProjectSettings\ProjectVersion.txt）。' + #13#10 +
              '请选择独立的工具安装目录，不要覆盖工程文件夹。';
    Exit;
  end;

  PathLen := Length(CleanPath);
  if PathLen > 115 then
  begin
    Result := '安装路径过长（当前 ' + IntToStr(PathLen) + ' 个字符，上限为 115 个字符）。' + #13#10 +
              '包内最长相对路径为 127 个字符，请缩短安装目录以避免超出 Windows MAX_PATH (260) 限制。';
    Exit;
  end;
end;

function SelectedComponentCount: Integer;
begin
  Result := 0;
#if TargetMode == "unified"
  if WizardIsComponentSelected('codex') then
    Result := Result + 1;
  if WizardIsComponentSelected('dsh') then
    Result := Result + 1;
  if WizardIsComponentSelected('antigravity') then
    Result := Result + 1;
#else
  Result := 1;
#endif
end;

function IsSingleSelected(const CompName: String): Boolean;
begin
#if TargetMode == "unified"
  Result := (SelectedComponentCount = 1) and WizardIsComponentSelected(CompName);
#else
  Result := True;
#endif
end;

function IsMultiSelected: Boolean;
begin
  Result := SelectedComponentCount > 1;
end;

function GetSetupCmdParams(Edition: String): String;
var
  Subdir: String;
  SetupCmd: String;
  Proj: String;
begin
#if TargetMode == "unified"
  Subdir := Edition;
#else
  Subdir := '{#SingleEditionSubdir}';
#endif
  SetupCmd := ExpandConstant('{app}') + '\' + Subdir + '\Setup.cmd';
  Proj := '';
  if UnityProjectEdit <> nil then
    Proj := Trim(UnityProjectEdit.Text);
  if Proj = '' then
    Result := '/c ""' + SetupCmd + '""'
  else if Edition = 'DSH' then
    Result := '/c ""' + SetupCmd + '" -Project "' + Proj + '""'
  else
    Result := '/c ""' + SetupCmd + '" -Project "' + Proj + '" & echo. & pause"';
end;

procedure OnUnityBrowseClick(Sender: TObject);
var
  SelectedDir: String;
begin
  SelectedDir := '';
  if UnityProjectEdit <> nil then
    SelectedDir := Trim(UnityProjectEdit.Text);
  if BrowseForFolder('选择目标 Unity 工程目录（包含 Assets\ 与 ProjectSettings\ProjectVersion.txt）', SelectedDir, False) then
    UnityProjectEdit.Text := SelectedDir;
end;

procedure InitializeWizard;
var
  UnityDescLabel: TNewStaticText;
  UnityFieldLabel: TNewStaticText;
begin
  WizardForm.WelcomeLabel2.Caption :=
    '这将在您的计算机上安装 {#AppName} {#AppVersion}。' + #13#10#13#10 +
    '本包已包含：' + #13#10 +
    '  • Avatar Workbench Unity 工作台与两个本地 MCP 服务' + #13#10 +
    '  • 便携 Python 3.13.16 与 Node.js 24.15.0（不修改系统 PATH）' + #13#10#13#10 +
    '需自行准备：' + #13#10 +
    '  • Codex / DSH / Google Antigravity 客户端及可用模型' + #13#10 +
    '  • Unity 编辑器、VRChat SDK、Modular Avatar 及模型与素材' + #13#10#13#10 +
    '注意：随包附带的 UnityMCP-VRC 受 CC BY-NC 4.0 非商业许可约束。';

  UnityProjectPage := CreateCustomPage(
    wpSelectTasks,
    '可选：选择目标 Unity 工程',
    '如暂不接入 Unity，可留空直接点击“下一步”。'
  );

  UnityDescLabel := TNewStaticText.Create(UnityProjectPage);
  UnityDescLabel.Parent := UnityProjectPage.Surface;
  UnityDescLabel.Left := 0;
  UnityDescLabel.Top := 0;
  UnityDescLabel.Width := UnityProjectPage.SurfaceWidth;
  UnityDescLabel.AutoSize := False;
  UnityDescLabel.WordWrap := True;
  UnityDescLabel.Height := ScaleY(72);
  UnityDescLabel.Caption :=
    '若在此选择已有的 VRChat Unity 工程（包含 Assets\ 与 ProjectSettings\ProjectVersion.txt），' +
    '安装完成页勾选运行 Setup.cmd 时将自动传入该工程路径。' + #13#10#13#10 +
    '安装程序本身不会修改您的 Unity 工程。';

  UnityFieldLabel := TNewStaticText.Create(UnityProjectPage);
  UnityFieldLabel.Parent := UnityProjectPage.Surface;
  UnityFieldLabel.Left := 0;
  UnityFieldLabel.Top := UnityDescLabel.Top + UnityDescLabel.Height + ScaleY(12);
  UnityFieldLabel.Width := UnityProjectPage.SurfaceWidth;
  UnityFieldLabel.Caption := 'Unity 工程目录（留空则稍后手动选择）：';

  UnityBrowseBtn := TNewButton.Create(UnityProjectPage);
  UnityBrowseBtn.Parent := UnityProjectPage.Surface;
  UnityBrowseBtn.Width := ScaleX(75);
  UnityBrowseBtn.Height := WizardForm.DirBrowseButton.Height;
  UnityBrowseBtn.Caption := '浏览(&R)...';
  UnityBrowseBtn.OnClick := @OnUnityBrowseClick;

  UnityProjectEdit := TNewEdit.Create(UnityProjectPage);
  UnityProjectEdit.Parent := UnityProjectPage.Surface;
  UnityProjectEdit.Left := 0;
  UnityProjectEdit.Top := UnityFieldLabel.Top + UnityFieldLabel.Height + ScaleY(8);
  UnityProjectEdit.Width := UnityProjectPage.SurfaceWidth - UnityBrowseBtn.Width - ScaleX(8);
  UnityProjectEdit.Text := '';

  UnityBrowseBtn.Left := UnityProjectEdit.Left + UnityProjectEdit.Width + ScaleX(8);
  UnityBrowseBtn.Top := UnityProjectEdit.Top + (UnityProjectEdit.Height - UnityBrowseBtn.Height) div 2;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (UnityProjectPage <> nil) and (PageID = UnityProjectPage.ID) and WizardSilent then
    Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  HardErr: String;
  TargetNorm: String;
  TempNorm: String;
  TmpNorm: String;
  ProjDir: String;
begin
  Result := True;

#if TargetMode == "unified"
  if CurPageID = wpSelectComponents then
  begin
    if SelectedComponentCount = 0 then
    begin
      if not WizardSilent then
        MsgBox('请至少选择一个要安装的版本（Codex、DSH 或 Antigravity）。', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
#endif

  if (CurPageID = wpSelectDir) and (not WizardSilent) then
  begin
    HardErr := CheckHardPathRules(WizardDirValue);
    if HardErr <> '' then
    begin
      MsgBox(HardErr, mbError, MB_OK);
      Result := False;
      Exit;
    end;

    if HasCmdHazardousChars(WizardDirValue) then
    begin
      MsgBox('安装路径不能包含以下可能破坏 .cmd 脚本的字符：& % ! ^ ;' + #13#10 +
             '请更换安装目录。', mbError, MB_OK);
      Result := False;
      Exit;
    end;

    TargetNorm := NormalizePath(WizardDirValue);
    TempNorm := NormalizePath(GetEnv('TEMP'));
    TmpNorm := NormalizePath(GetEnv('TMP'));
    if IsUnderOrEqual(TargetNorm, TempNorm) or IsUnderOrEqual(TargetNorm, TmpNorm) then
    begin
      if MsgBox('检测到安装路径位于系统临时目录（%TEMP% / %TMP%）下。' + #13#10 +
                '临时目录可能被系统或清理工具清除，建议改用固定路径。' + #13#10#13#10 +
                '是否仍要继续安装到该位置？', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;

  if (UnityProjectPage <> nil) and (UnityProjectEdit <> nil) and (CurPageID = UnityProjectPage.ID) and (not WizardSilent) then
  begin
    ProjDir := Trim(UnityProjectEdit.Text);
    if ProjDir <> '' then
    begin
      if HasCmdHazardousChars(ProjDir) then
      begin
        MsgBox('Unity 工程路径不能包含以下可能破坏 .cmd 脚本的字符：& % ! ^ ;' + #13#10 +
               '请重新选择，或清空该栏位稍后再运行 Setup.cmd。', mbError, MB_OK);
        Result := False;
        Exit;
      end;
      if not IsUnityProjectDir(ProjDir) then
      begin
        MsgBox('所选目录不是有效的 Unity 工程目录（未同时找到 Assets\ 与 ProjectSettings\ProjectVersion.txt）。' + #13#10 +
               '请重新选择，或清空该栏位稍后再运行 Setup.cmd。', mbError, MB_OK);
        Result := False;
        Exit;
      end;
      if FileExists(AddBackslash(ProjDir) + 'Temp\UnityLockfile') then
      begin
        if MsgBox('检测到 Temp\UnityLockfile，目标 Unity 工程似乎处于打开状态。' + #13#10 +
                  '在运行 Setup.cmd 前请先保存并关闭 Unity。是否仍保留该路径？',
                  mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then
        begin
          Result := False;
          Exit;
        end;
      end;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := CheckHardPathRules(ExpandConstant('{app}'));
end;

function ShouldLaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:LAUNCHAFTERUPDATE|0}') = '1';
end;

function AnyLocalDirExists: Boolean;
begin
#if TargetMode == "unified"
  Result := DirExists(ExpandConstant('{app}\Codex\local')) or
            DirExists(ExpandConstant('{app}\DSH\local')) or
            DirExists(ExpandConstant('{app}\Antigravity\local'));
#else
  Result := DirExists(ExpandConstant('{app}\{#SingleEditionSubdir}\local'));
#endif
end;

procedure RemoveLocalDirIfExists(const Subdir: String);
var
  LocalPath: String;
  ParentPath: String;
begin
  ParentPath := ExpandConstant('{app}') + '\' + Subdir;
  LocalPath := ParentPath + '\local';
  if DirExists(LocalPath) then
    DelTree(LocalPath, True, True, True);
  RemoveDir(ParentPath);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteLocalData := False;
    if (not UninstallSilent) and AnyLocalDirExists then
    begin
      if MsgBox('检测到安装目录中存在运行配置与回滚备份（local\ 目录）。' + #13#10#13#10 +
                '是否一并删除这些数据？选择“否”（默认）将保留 local\ 目录。' + #13#10 +
                '（注：%LOCALAPPDATA%\AvatarWorkbench 与 Unity 工程永远不会被修改。）',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DeleteLocalData := True;
      end;
    end;
  end
  else if (CurUninstallStep = usPostUninstall) and DeleteLocalData then
  begin
#if TargetMode == "unified"
    RemoveLocalDirIfExists('Codex');
    RemoveLocalDirIfExists('DSH');
    RemoveLocalDirIfExists('Antigravity');
#else
    RemoveLocalDirIfExists('{#SingleEditionSubdir}');
#endif
    RemoveDir(ExpandConstant('{app}'));
  end;
end;
