Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\YHMX.SpaceManager"
!define APP "Volmica"
!ifndef VERSION
 !define VERSION "1.3.1-rc.3"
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
; Embedded helper and payload are verified by hash. Do not encode build-host file dates.
SetDateSave off
ShowInstDetails hide
ShowUninstDetails hide
BrandingText "Volmica  ${VERSION}    ·    YHMX"
VIProductVersion "1.3.1.3"
VIAddVersionKey /LANG=2052 "ProductName" "${APP}"
VIAddVersionKey /LANG=2052 "CompanyName" "YHMX"
VIAddVersionKey /LANG=2052 "FileDescription" "Volmica 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "YHMX"
!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_ABORTWARNING
!include "nsDialogs.nsh"

Var Previous
Var VersionFound
Var Mode
Var DeskMode
Var DeskBox
Var FolderInput
Var Outcome
Var ActionTitle
Var ActionText
Var ActionButton
Var SizeMB

!define MUI_PAGE_HEADER_TEXT "Volmica  ${VERSION}  ·  使用许可"
!define MUI_PAGE_HEADER_SUBTEXT "仅为当前用户安装。安装包未签名，请先核对 SHA-256。"
!define MUI_LICENSEPAGE_TEXT_TOP "请阅读 PolyForm Noncommercial 1.0.0 非商业许可。"
!define MUI_LICENSEPAGE_BUTTON "同意并继续(&A)"
!insertmacro MUI_PAGE_LICENSE "LICENSE.txt"
Page custom OptionsShow OptionsLeave
!define MUI_PAGE_HEADER_TEXT "$ActionTitle"
!define MUI_PAGE_HEADER_SUBTEXT "正在核对文件并更新安装记录，请稍候。"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Volmica.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 Volmica"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_TEXT_LARGE
!define MUI_FINISHPAGE_TEXT "$Outcome"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "请先从托盘退出 Volmica。卸载会移除程序文件和经核实的快捷方式，保留自建或改动的入口以及本机资料。如已保存模型密钥，可在卸载前到设置中移除。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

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
 StrCpy $DeskMode "auto"
 ${GetParameters} $0
 ${GetOptions} $0 "/DESKTOP=" $1
 ${IfNot} ${Errors}
  ${If} $1 == "1"
   StrCpy $DeskMode "on"
  ${ElseIf} $1 == "0"
   StrCpy $DeskMode "off"
  ${Else}
   MessageBox MB_OK|MB_ICONSTOP "桌面选项仅支持 /DESKTOP=1 或 /DESKTOP=0。" /SD IDOK
   SetErrorLevel 2
   Abort
  ${EndIf}
 ${EndIf}
 ClearErrors
 ReadRegStr $Previous HKCU "${KEY}" "InstallLocation"
 StrCpy $ActionTitle "安装 Volmica"
 StrCpy $ActionButton "安装(&I)"
 StrCpy $ActionText "选择安装位置和快捷方式。安装完成后可自行决定是否打开程序。"
 ${If} $Previous != ""
  StrCpy $INSTDIR "$Previous"
  ReadRegStr $VersionFound HKCU "${KEY}" "DisplayVersion"
  StrCpy $ActionText "已检测到其他版本。请先从托盘退出程序，并备份本机资料。"
  StrCpy $ActionTitle "更新 Volmica"
  StrCpy $ActionButton "更新(&U)"
  ${If} $VersionFound == "${VERSION}"
   StrCpy $ActionText "将核对安装清单，修复当前版本或更新已识别的旧版。请先退出程序并备份资料。"
   StrCpy $ActionTitle "修复或更新 Volmica"
   StrCpy $ActionButton "继续(&R)"
  ${EndIf}
 ${EndIf}
 ClearErrors
FunctionEnd

Function un.onInit
 StrCpy $DeskMode "auto"
FunctionEnd

Function BrowseFolder
 Pop $0
 ${NSD_GetText} $FolderInput $1
 nsDialogs::SelectFolderDialog "选择一个空目录安装 Volmica" "$1"
 Pop $0
 ${If} $0 != "error"
  StrLen $1 $0
  ${If} $1 == 3
   StrCpy $0 "$0Volmica"
  ${EndIf}
  ${NSD_SetText} $FolderInput "$0"
 ${EndIf}
FunctionEnd

Function FolderChanged
 Pop $0
 ${NSD_GetText} $FolderInput $INSTDIR
FunctionEnd

Function DesktopChanged
 Pop $0
 ${NSD_GetState} $DeskBox $1
 ${If} $1 == ${BST_CHECKED}
  StrCpy $DeskMode "on"
 ${Else}
  StrCpy $DeskMode "off"
 ${EndIf}
FunctionEnd

Function OptionsShow
 !insertmacro MUI_HEADER_TEXT "$ActionTitle" "$ActionText"
 nsDialogs::Create 1018
 Pop $0
 ${If} $0 == "error"
  SetErrorLevel 7
  Quit
 ${EndIf}
 GetDlgItem $0 $HWNDPARENT 1
 SendMessage $0 ${WM_SETTEXT} 0 "STR:$ActionButton"
 SectionGetSize 0 $SizeMB
 IntOp $SizeMB $SizeMB + 1023
 IntOp $SizeMB $SizeMB / 1024
 ${NSD_CreateLabel} 0 0 100% 11u "安装位置(&L)"
 Pop $0
 ${If} $Previous == ""
  ${NSD_CreateDirRequest} 0 14u 78% 14u "$INSTDIR"
  Pop $FolderInput
  ${NSD_OnChange} $FolderInput FolderChanged
  ${NSD_CreateButton} 80% 13u 20% 16u "浏览(&B)…"
  Pop $0
  ${NSD_OnClick} $0 BrowseFolder
  ${NSD_CreateLabel} 0 33u 100% 21u "约需 $SizeMB MB。请选择本机 NTFS 磁盘上的新目录或空目录。"
  Pop $0
 ${Else}
  ${NSD_CreateDirRequest} 0 14u 100% 14u "$INSTDIR"
  Pop $FolderInput
  ${NSD_Edit_SetReadOnly} $FolderInput 1
  ${NSD_CreateLabel} 0 33u 100% 21u "已锁定原安装位置。请预留约 $SizeMB MB 供暂存，个人资料会保留。"
  Pop $0
 ${EndIf}
 ${NSD_CreateCheckbox} 0 57u 100% 14u "在桌面创建 Volmica 快捷方式(&D)"
 Pop $DeskBox
 ; 这里只决定如何显示。真正的归属、目标、指纹和写入权限均在事务内核实。
 ${If} $DeskMode == "on"
  ${NSD_Check} $DeskBox
 ${ElseIf} $DeskMode == "auto"
  ${If} $Previous == ""
   ${NSD_Check} $DeskBox
  ${Else}
   ReadINIStr $0 "$Previous\SpaceManager.install.ini" "Installation" "Product"
   ${If} $0 == "YHMX.Volmica.3"
   ${OrIf} $0 == "YHMX.Volmica.4"
    ReadINIStr $1 "$Previous\SpaceManager.install.ini" "Installation" "DesktopHash"
    ${If} $1 != ""
    ${AndIf} ${FileExists} "$DESKTOP\Volmica.lnk"
     ${NSD_Check} $DeskBox
    ${EndIf}
   ${Else}
    ${NSD_Check} $DeskBox
   ${EndIf}
  ${EndIf}
 ${EndIf}
 ${NSD_OnClick} $DeskBox DesktopChanged
 ${NSD_CreateLabel} 0 75u 100% 22u "已有同名图标会保留。取消勾选只移除本安装程序创建且未经改动的桌面图标。"
 Pop $0
 ${NSD_CreateLabel} 0 105u 100% 24u "首次打开时可选择要扫描的磁盘。安装中断后，请保留原目录和临时文件，用同一安装包和路径重试。"
 Pop $0
 nsDialogs::Show
FunctionEnd

Function OptionsLeave
 ${NSD_GetText} $FolderInput $0
 StrLen $1 $0
 StrCpy $2 $0 2 1
 StrCpy $3 $0 1 -1
 ${If} $1 < 4
 ${OrIf} $1 > 175
 ${OrIf} $2 != ":\"
 ${OrIf} $3 == "\"
 ${OrIf} $0 != $INSTDIR
  MessageBox MB_OK|MB_ICONEXCLAMATION "请使用本机磁盘的完整目录，最多 175 个字符，末尾不加反斜杠。"
  Abort
 ${EndIf}
 ${If} $Previous == ""
 ${AndIfNot} ${FileExists} "$INSTDIR.volmica-*.txn"
  ${DirState} "$INSTDIR" $1
  ${If} $1 == 1
   MessageBox MB_OK|MB_ICONEXCLAMATION "此目录已有文件。请新建空目录，不要选择便携版或个人资料目录。"
   Abort
  ${EndIf}
 ${EndIf}
 ClearErrors
FunctionEnd

!macro BeginTransaction
 SetShellVarContext current
 SetRegView 64
 StrCpy $Mode "normal"
 IfSilent 0 +2
  StrCpy $Mode "silent"
 DetailPrint "正在准备安装组件…"
 SetDetailsPrint none
 ClearErrors
 InitPluginsDir
 IfErrors unpackFailed
 SetOutPath "$PLUGINSDIR"
 File /oname=Volmica.Setup.exe "${ENGINE}"
 IfErrors unpackFailed
!macroend

!macro RunTransaction ACTION
 SetOutPath "$PLUGINSDIR"
 IfErrors unpackFailed
 SetDetailsPrint both
 retryTransaction:
 !if "${ACTION}" == "install"
  DetailPrint "正在核对安装包、暂存程序文件并更新快捷方式…"
 !else
  DetailPrint "正在核对文件和快捷方式，保留个人资料…"
 !endif
 ClearErrors
 ExecWait '"$PLUGINSDIR\Volmica.Setup.exe" ${ACTION} "$INSTDIR" $Mode $DeskMode' $0
 IfErrors unpackFailed
 StrCpy $Outcome "可从安装目录中的 Volmica.exe 打开程序。"
 StrCmp $0 "0" transactionDone
 StrCmp $0 "10" desktopReady
 StrCmp $0 "11" desktopConflict
 StrCmp $0 "12" desktopUnavailable
 StrCmp $0 "13" desktopRemoved
 StrCmp $0 "14" resumed
 StrCmp $0 "8" recoveryNeeded
 StrCmp $0 "5" alreadyRunning
 StrCmp $0 "4" unpackFailed
 StrCpy $1 "未完成操作。请退出托盘程序，核对文件和目录权限后重试。"
 ${If} $0 == "20"
  StrCpy $1 "安装位置不可用。首次安装请选本机 NTFS 磁盘上的空目录，不要使用便携目录或目录联接。"
 ${ElseIf} $0 == "21"
  StrCpy $1 "安装记录或文件与原版不一致。请保留原目录和资料，使用与原版匹配的安装包核对，勿手动覆盖。"
 ${ElseIf} $0 == "22"
  StrCpy $1 "磁盘空间不足。请为临时目录和安装位置腾出空间，再用同一安装包重试。"
 ${ElseIf} $0 == "23"
  StrCpy $1 "没有读写权限。请使用原安装账户，检查安装目录和快捷方式的访问权限。"
 ${ElseIf} $0 == "24"
  StrCpy $1 "文件正在使用。请从托盘退出 Volmica，关闭占用文件的程序再重试。"
 ${ElseIf} $0 == "25"
  StrCpy $1 "解包内容不完整。请重新核对下载文件的 SHA-256，并检查临时目录余量。"
 ${ElseIf} $0 == "26"
  StrCpy $1 "无法核实或移除原桌面快捷方式。请检查桌面目录的权限和占用，解除后再重试。"
 ${ElseIf} $0 == "27"
  StrCpy $1 "版本或安装包不匹配。请使用对应的原安装包，不要直接覆盖降级。"
 ${EndIf}
 ${If} $0 == "22"
 ${OrIf} $0 == "23"
 ${OrIf} $0 == "24"
 ${OrIf} $0 == "26"
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$1" /SD IDCANCEL IDRETRY retryTransaction
 ${Else}
  MessageBox MB_OK|MB_ICONSTOP "$1" /SD IDOK
 ${EndIf}
 SetErrorLevel 6
 Abort
 alreadyRunning:
 MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "另一次安装或卸载仍在进行，请在它结束后重试。" /SD IDCANCEL IDRETRY retryTransaction
 SetErrorLevel 5
 Abort
 recoveryNeeded:
 MessageBox MB_OK|MB_ICONSTOP "上次操作仍需恢复或清理。保留原目录及旁边的 .volmica- 文件，关闭占用程序后用同一安装包和相同目录重试。恢复前请勿启动应用。" /SD IDOK
 SetErrorLevel 8
 Abort
 unpackFailed:
 MessageBox MB_OK|MB_ICONSTOP "未能准备安装组件。请核对校验值、临时目录空间与权限后重试。" /SD IDOK
 SetErrorLevel 7
 Abort
 desktopReady:
 StrCpy $Outcome "桌面快捷方式已就绪。$\r$\n$\r$\n双击桌面上的 Volmica 即可打开程序。"
 Goto transactionDone
 desktopConflict:
 StrCpy $Outcome "已保留桌面上的同名图标。$\r$\n$\r$\n可从安装目录打开 Volmica.exe。移开同名图标后，再次运行安装包并勾选桌面选项即可。"
 Goto transactionDone
 desktopUnavailable:
 StrCpy $Outcome "未能确认桌面快捷方式。$\r$\n$\r$\n可从安装目录打开 Volmica.exe。检查桌面权限后，可重新运行安装包并勾选桌面选项。"
 Goto transactionDone
 desktopRemoved:
 StrCpy $Outcome "已移除本安装程序创建的桌面快捷方式。可从安装目录打开 Volmica.exe。"
 Goto transactionDone
 resumed:
 StrCpy $Outcome "上次操作已完成，暂存文件已清理。如需更改快捷方式，请再次运行安装包。"
 transactionDone:
 !if "${ACTION}" == "install"
  SetDetailsPrint none
  SetOutPath "$INSTDIR"
  SetDetailsPrint both
  DetailPrint "安装记录和程序文件已核对。"
 !else
  DetailPrint "程序已卸载。已保留个人资料和不属于本次安装的入口。"
 !endif
 SetErrorLevel 0
!macroend

Section "安装"
 !insertmacro BeginTransaction
 !ifdef MODERN_FILES
 !include /CHARSET=UTF8 "${MODERN_FILES}"
 !else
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
 !endif
 WriteUninstaller "$PLUGINSDIR\content\卸载Volmica.exe"
 IfErrors unpackFailed
 !insertmacro RunTransaction install
SectionEnd

Section "Uninstall"
 !insertmacro BeginTransaction
 !insertmacro RunTransaction remove
SectionEnd
