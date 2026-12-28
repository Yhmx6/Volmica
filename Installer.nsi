Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\YHMX.SpaceManager"
!define APP "Volmica"
!ifndef VERSION
 !define VERSION "1.3.0"
!endif
!ifndef PAYLOAD
 !define PAYLOAD "dist\volmica-payload"
!endif
!ifndef ENGINE
 !error "Use Build.ps1 to generate the verified transaction helper"
!endif
!define ICON "SpaceManager\Assets\App.ico"
!ifndef OUTPUT_EXE
 !define OUTPUT_EXE "dist\Volmica-安装.exe"
!endif

Name "${APP}"
Caption "${APP}  ${VERSION}"
OutFile "${OUTPUT_EXE}"
InstallDir "$LOCALAPPDATA\Programs\YHMX.SpaceManager"
RequestExecutionLevel user
ManifestSupportedOS all
SetCompressor /SOLID zlib
SetOverwrite on
ShowInstDetails show
ShowUninstDetails show
BrandingText "YHMX  /  Windows 10 + 11 x64"
VIProductVersion "1.3.0.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP}"
VIAddVersionKey /LANG=2052 "CompanyName" "YHMX"
VIAddVersionKey /LANG=2052 "FileDescription" "Volmica 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "YHMX"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "安装 Volmica"
!define MUI_WELCOMEPAGE_TEXT "查看真实占用和本机预览，用合集跨盘分组，通过画板查找工程引用。$\r$\n$\r$\n本程序未签名，只为当前用户安装。请先核对下载校验值。首次启动直接选择磁盘，在本机扫描。使用统计只列出能识别的应用和游戏。$\r$\n$\r$\n升级前请退出旧版并备份数据目录。首次升级主库时会另存一份旧库副本。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "LICENSE.txt"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Volmica.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 Volmica"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_TEXT "安装完成。可从安装目录打开 Volmica。若开始菜单已有同名入口，会保留原入口。$\r$\n$\r$\n首次打开可选择磁盘扫描。使用统计、文件问答和分类设置均可按需查看。"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "卸载程序只移除本次安装的程序文件和入口。标签、合集、关联记录、扫描索引和操作清单保留在本机。如已保存模型密钥，可在卸载前到设置中移除。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Var Previous
Var Mode
Function .onInit
 SetShellVarContext current
 SetRegView 64
 ${IfNot} ${RunningX64}
  MessageBox MB_OK|MB_ICONSTOP "需要 64 位 Windows。" /SD IDOK
  SetErrorLevel 2
  Abort
 ${EndIf}
 ReadRegStr $0 HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
 IntCmp $0 19045 winOK tooOld winOK
 tooOld:
  MessageBox MB_OK|MB_ICONSTOP "请使用 Windows 10 22H2（19045）或 Windows 11 的 x64 环境。" /SD IDOK
  SetErrorLevel 2
  Abort
 winOK:
 ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
 IntCmp $0 528040 netOK noNet netOK
 noNet:
  MessageBox MB_OK|MB_ICONSTOP "需要 .NET Framework 4.8 或更高版本。请先检查系统组件。" /SD IDOK
  SetErrorLevel 2
  Abort
 netOK:
 ReadRegStr $Previous HKCU "${KEY}" "InstallLocation"
 ${If} $Previous != ""
  StrCpy $INSTDIR "$Previous"
 ${EndIf}
FunctionEnd

!macro BeginTransaction
 SetShellVarContext current
 SetRegView 64
 StrCpy $Mode "normal"
 IfSilent 0 +2
  StrCpy $Mode "silent"
 InitPluginsDir
 ClearErrors
 SetOutPath "$PLUGINSDIR"
 File /oname=Volmica.Setup.exe "${ENGINE}"
 IfErrors unpackFailed
!macroend

!macro RunTransaction ACTION
 SetOutPath "$PLUGINSDIR"
 ClearErrors
 ExecWait '"$PLUGINSDIR\Volmica.Setup.exe" ${ACTION} "$INSTDIR" $Mode' $0
 IfErrors unpackFailed
 StrCmp $0 "0" transactionDone
 StrCmp $0 "8" recoveryNeeded
 StrCmp $0 "5" alreadyRunning
 MessageBox MB_OK|MB_ICONSTOP "未完成操作。请彻底退出程序，检查本机 NTFS 目录、权限、余量和文件占用。首次安装请选择空目录，升级请沿用已核实的原目录。不要覆盖安装旧版。" /SD IDOK
 SetErrorLevel 6
 Abort
 alreadyRunning:
 MessageBox MB_OK|MB_ICONSTOP "另一次安装或卸载仍在进行，请稍后重试。" /SD IDOK
 SetErrorLevel 5
 Abort
 recoveryNeeded:
 MessageBox MB_OK|MB_ICONSTOP "切换或清理尚未完成。保留原目录及旁边的 .volmica- 文件，关闭占用程序后使用同一安装包和相同目录重试。恢复前请勿启动应用。" /SD IDOK
 SetErrorLevel 8
 Abort
 unpackFailed:
 MessageBox MB_OK|MB_ICONSTOP "未能准备安装组件。请核对校验值、可用空间与权限后重试。" /SD IDOK
 SetErrorLevel 7
 Abort
 transactionDone:
 SetErrorLevel 0
!macroend

Section "安装"
 !insertmacro BeginTransaction
 SetOutPath "$PLUGINSDIR\content"
 File "${PAYLOAD}\Volmica.exe"
 File "${PAYLOAD}\Volmica.exe.config"
 File "${PAYLOAD}\*.dll"
 File "${PAYLOAD}\使用说明.html"
 File "${PAYLOAD}\LICENSE.txt"
 IfErrors unpackFailed
 SetOutPath "$PLUGINSDIR\content\ThirdParty"
 File "${PAYLOAD}\ThirdParty\*.txt"
 IfErrors unpackFailed
 WriteUninstaller "$PLUGINSDIR\content\卸载Volmica.exe"
 IfErrors unpackFailed
 !insertmacro RunTransaction install
SectionEnd

Section "Uninstall"
 !insertmacro BeginTransaction
 !insertmacro RunTransaction remove
SectionEnd
