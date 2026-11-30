; Native, per-user installer. All application files, including one .NET runtime,
; are supplied explicitly by the generated Files.nsh. No runtime download.
Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
CRCCheck force
ManifestDPIAware true
ManifestSupportedOS all
!include "MUI2.nsh"
!include "nsDialogs.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

!define APP "打印与扫描"
Name "${APP}"
Caption "${APP} 安装程序"
OutFile "${SETUP_OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\PrintScan"
Icon "${APP_ICON}"
BrandingText " "
ShowInstDetails nevershow
AutoCloseWindow false
SetFont "Microsoft YaHei UI" 9
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "FileDescription" "${APP} 安装程序"
VIAddVersionKey /LANG=2052 "LegalCopyright" "PrintScan"
!define MUI_ICON "${APP_ICON}"
!define MUI_BGCOLOR "FFFFFF"
!define MUI_INSTFILESPAGE_HEADER_TEXT "正在安装"
!define MUI_INSTFILESPAGE_HEADER_SUBTEXT " "
!define MUI_CUSTOMFUNCTION_ABORT NativeUserAbort
Page custom DirectoryCreate DirectoryLeave
!insertmacro MUI_PAGE_INSTFILES
Page custom FinishCreate FinishLeave
!insertmacro MUI_LANGUAGE "SimpChinese"

Var PathInput
Var InstallPath
Var ErrorLabel
Var LaunchCheckbox
Var SetupMutex
Var Installing
Var Installed
Var PreviousTarget
Var FinishMessage

Function CheckApplicationClosed
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\PrintScan.Desktop") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONINFORMATION "请先从通知区域退出正在运行的扫描程序，再安装。"
    Abort
  ${EndIf}
FunctionEnd

Function .onInit
  ; Path selection and validation are deliberately interactive.
  IfSilent unsupported_silent interactive
  unsupported_silent:
    SetErrorLevel 1
    Quit
  interactive:
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "需要 Windows 10/11 64 位。"
    Quit
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "需要 Windows 10/11 64 位。"
    Quit
  ${EndIf}
  ${IfNot} ${AtLeastBuild} 17763
    MessageBox MB_OK|MB_ICONSTOP "需要 Windows 10 1809 或更高版本。建议使用 Windows 10 22H2 或 Windows 11。"
    Quit
  ${EndIf}
  SetRegView 64
  SetShellVarContext current
  StrCpy $Installing 0
  StrCpy $Installed 0
  StrCpy $FinishMessage "可以开始使用了。"
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\PrintScan.Setup") p.r0 ?e'
  Pop $1
  StrCpy $SetupMutex $0
  ${If} $1 == 183
    MessageBox MB_OK|MB_ICONINFORMATION "安装程序已打开。"
    Quit
  ${EndIf}
  Call CheckApplicationClosed
  ReadRegStr $0 HKCU "Software\PrintScan" "InstallDirectory"
  ${If} $0 != ""
    StrCpy $INSTDIR $0
  ${Else}
    IfFileExists "$INSTDIR\1.2.0\PrintScan.exe" 0 +2
      StrCpy $INSTDIR "$INSTDIR\1.2.0"
  ${EndIf}
  StrCpy $PreviousTarget $INSTDIR
FunctionEnd

Function .onGUIEnd
  ${If} $SetupMutex != 0
    System::Call 'kernel32::CloseHandle(p $SetupMutex)'
  ${EndIf}
FunctionEnd

Function NativeUserAbort
  ${If} $Installing == 1
    Abort
  ${EndIf}
FunctionEnd

Function DirectoryCreate
  !insertmacro MUI_HEADER_TEXT "${APP}" "选择安装位置"
  nsDialogs::Create 1018
  Pop $0
  SetCtlColors $0 "" "FFFFFF"
  ${NSD_CreateLabel} 0 10u 100% 12u "安装位置"
  Pop $0
  SetCtlColors $0 "" "FFFFFF"
  ${NSD_CreateText} 0 31u 79% 15u "$INSTDIR"
  Pop $PathInput
  ${NSD_CreateBrowseButton} 82% 30u 18% 17u "浏览…"
  Pop $0
  ${NSD_OnClick} $0 BrowseDirectory
  ${NSD_CreateLabel} 0 58u 100% 32u ""
  Pop $ErrorLabel
  SetCtlColors $ErrorLabel "A4262C" "FFFFFF"
  ${NSD_OnChange} $PathInput PathChanged
  GetDlgItem $0 $HWNDPARENT 1
  SendMessage $0 ${WM_SETTEXT} 0 "STR:安装"
  GetDlgItem $0 $HWNDPARENT 2
  SendMessage $0 ${WM_SETTEXT} 0 "STR:取消"
  System::Call 'user32::SetFocus(p $PathInput)'
  nsDialogs::Show
FunctionEnd

Function PathChanged
  Pop $0
  ${NSD_SetText} $ErrorLabel ""
FunctionEnd

Function BrowseDirectory
  Pop $0
  ${NSD_GetText} $PathInput $INSTDIR
  nsDialogs::SelectFolderDialog "选择安装位置" "$INSTDIR"
  Pop $0
  ${If} $0 != error
    ${NSD_SetText} $PathInput $0
  ${EndIf}
FunctionEnd

Function DirectoryLeave
  ; Keep raw input outside $INSTDIR, which sanitizes reserved characters.
  ${NSD_GetText} $PathInput $InstallPath
  ExpandEnvStrings $InstallPath "$InstallPath"
  ; Match the previous installer's outer-whitespace handling.
  trim_start:
    StrCpy $0 $InstallPath 1
    StrCmp $0 " " 0 trim_end
    StrCpy $InstallPath $InstallPath "" 1
    Goto trim_start
  trim_end:
    StrCpy $0 $InstallPath 1 -1
    StrCmp $0 " " 0 absolute_check
    StrCpy $InstallPath $InstallPath -1
    Goto trim_end
  absolute_check:
    StrCmp $InstallPath "" invalid_path
    StrCpy $0 $InstallPath 2
    StrCmp $0 "\\" full_path
    StrCpy $0 $InstallPath 1 1
    StrCmp $0 ":" 0 invalid_path
    StrCpy $0 $InstallPath 1 2
    StrCmp $0 "\" full_path
    StrCmp $0 "/" 0 invalid_path
  full_path:
    StrCpy $0 $InstallPath 4
    StrCmp $0 "\\?\" invalid_path
    StrCmp $0 "\\.\" invalid_path
    ; The NSIS instruction rejects missing targets. The Win32 API only
    ; normalizes the path, so first-time installation can create it below.
    System::Call 'kernel32::GetFullPathNameW(w "$InstallPath", i ${NSIS_MAX_STRLEN}, w .r0, p 0) i.r1'
    ${If} $1 == 0
      Goto invalid_path
    ${EndIf}
    ${If} $1 >= ${NSIS_MAX_STRLEN}
      Goto invalid_path
    ${EndIf}
    StrCpy $InstallPath $0
    StrCmp $InstallPath "" invalid_path
    ; Reject reserved punctuation, except the drive colon.
    StrCpy $1 0
  char_loop:
    StrCpy $0 $InstallPath 1 $1
    StrCmp $0 "" root_check
    StrCmp $0 '$\"' invalid_path
    StrCmp $0 "<" invalid_path
    StrCmp $0 ">" invalid_path
    StrCmp $0 "|" invalid_path
    StrCmp $0 "?" invalid_path
    StrCmp $0 "*" invalid_path
    StrCmp $0 ":" 0 char_next
    IntCmp $1 1 char_next invalid_path invalid_path
  char_next:
    IntOp $1 $1 + 1
    Goto char_loop
  root_check:
    ${GetRoot} "$InstallPath" $0
    StrCpy $1 $InstallPath
  strip_target_slash:
    StrCpy $2 $1 1 -1
    StrCmp $2 "\" 0 strip_root_slash
    StrCpy $1 $1 -1
    Goto strip_target_slash
  strip_root_slash:
    StrCpy $2 $0 1 -1
    StrCmp $2 "\" 0 compare_root
    StrCpy $0 $0 -1
    Goto strip_root_slash
  compare_root:
    StrCmp $1 $0 root_error
    StrCpy $InstallPath $1
    StrLen $0 $InstallPath
    ${If} $0 > ${MAX_TARGET_LENGTH}
      ${NSD_SetText} $ErrorLabel "安装路径太长，请选择短一些的文件夹。"
      Abort
    ${EndIf}
    System::Call 'kernel32::GetFileAttributesW(w "$InstallPath") i.r0'
    ${If} $0 != -1
      IntOp $0 $0 & 16
      ${If} $0 == 0
        ${NSD_SetText} $ErrorLabel "该路径是文件，请选择文件夹。"
        Abort
      ${EndIf}
    ${EndIf}
    StrCpy $INSTDIR $InstallPath
    Call CheckApplicationClosed
    ClearErrors
    CreateDirectory "$InstallPath"
    IfErrors write_error
    ; Only one private, empty write probe; Windows removes it on handle close.
    System::Call 'kernel32::GetTickCount() i.r2'
    System::Call 'kernel32::CreateFileW(w "$InstallPath\.printscan-install-$2.tmp", i 0x40000000, i 0, p 0, i 1, i 0x04000100, p 0) p.r0'
    StrCmp $0 -1 write_error
    System::Call 'kernel32::CloseHandle(p r0)'
    ${NSD_SetText} $PathInput "$InstallPath"
    Return
  invalid_path:
    ${NSD_SetText} $ErrorLabel "请选择完整、有效的安装路径。"
    Abort
  root_error:
    ${NSD_SetText} $ErrorLabel "请选择磁盘中的文件夹，不要选择磁盘根目录。"
    Abort
  write_error:
    ${NSD_SetText} $ErrorLabel "无法写入该位置，请选择其他文件夹。"
    Abort
FunctionEnd

Section "程序文件"
  Call CheckApplicationClosed
  StrCpy $Installing 1
  SetAutoClose true
  GetDlgItem $0 $HWNDPARENT 2
  EnableWindow $0 0
  SetOverwrite on
  SetDetailsPrint textonly
  DetailPrint "正在安装程序…"
  ClearErrors
  !include "${FILE_LIST}"
  IfErrors install_error
  SetOutPath "$INSTDIR"
  DetailPrint "正在核对文件和运行环境…"
  ; The small verifier shares the app's runtime; it carries no second runtime.
  ; It performs no UI, WIA, printing, tunnel or registration actions.
  nsExec::ExecToStack /TIMEOUT=120000 '"$INSTDIR\PrintScanInstallCheck.exe" ${MANIFEST_SHA256}'
  Pop $0
  Pop $1
  StrCmp $0 "0" 0 verification_error
  DetailPrint "正在创建快捷方式…"
  ClearErrors
  CreateShortCut "$DESKTOP\${APP}.lnk" "$INSTDIR\PrintScan.exe" "" "$INSTDIR\PrintScan.exe" 0 SW_SHOWNORMAL "" "${APP}"
  CreateDirectory "$SMPROGRAMS\${APP}"
  CreateShortCut "$SMPROGRAMS\${APP}\${APP}.lnk" "$INSTDIR\PrintScan.exe" "" "$INSTDIR\PrintScan.exe" 0 SW_SHOWNORMAL "" "${APP}"
  CreateShortCut "$SMPROGRAMS\${APP}\使用说明.lnk" "$INSTDIR\Components\使用说明.txt"
  IfErrors shortcut_error
  ClearErrors
  WriteRegStr HKCU "Software\PrintScan" "InstallDirectory" "$INSTDIR"
  IfErrors shortcut_error
  ClearErrors
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "PrintScan"
  IfErrors no_startup
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "PrintScan" '"$INSTDIR\PrintScan.exe" --background'
    IfErrors shortcut_error
  no_startup:
  ClearErrors
  ${If} $INSTDIR != $PreviousTarget
    IfFileExists "$PreviousTarget\PrintScan.exe" 0 +2
      StrCpy $FinishMessage "若使用机身扫描，请在应用中重新允许防火墙通信。"
  ${EndIf}
  StrCpy $Installed 1
  StrCpy $Installing 0
  SetErrorLevel 0
  Goto section_done
  verification_error:
    MessageBox MB_OK|MB_ICONSTOP "文件或运行环境校验未通过，安装未完成。请重新下载安装包后重试。$\r$\n$\r$\n$1"
    SetErrorLevel 2
    Abort
  shortcut_error:
    MessageBox MB_OK|MB_ICONSTOP "无法创建快捷方式，安装未完成。请检查目录权限后重试。"
    SetErrorLevel 3
    Abort
  install_error:
    MessageBox MB_OK|MB_ICONSTOP "无法完整写入程序文件，请检查可用空间和目录权限后重试。"
    SetErrorLevel 4
    Abort
  section_done:
SectionEnd

Function .onInstFailed
  StrCpy $Installing 0
  GetDlgItem $0 $HWNDPARENT 2
  EnableWindow $0 1
FunctionEnd

Function FinishCreate
  ${If} $Installed != 1
    Abort
  ${EndIf}
  !insertmacro MUI_HEADER_TEXT "安装完成" " "
  nsDialogs::Create 1018
  Pop $0
  SetCtlColors $0 "" "FFFFFF"
  ${NSD_CreateLabel} 0 12u 100% 30u "$FinishMessage"
  Pop $0
  SetCtlColors $0 "" "FFFFFF"
  ${NSD_CreateCheckbox} 0 53u 100% 15u "打开${APP}"
  Pop $LaunchCheckbox
  SetCtlColors $LaunchCheckbox "" "FFFFFF"
  ${NSD_Check} $LaunchCheckbox
  GetDlgItem $0 $HWNDPARENT 1
  SendMessage $0 ${WM_SETTEXT} 0 "STR:关闭"
  EnableWindow $0 1
  System::Call 'user32::SetFocus(p r0)'
  GetDlgItem $0 $HWNDPARENT 2
  ShowWindow $0 ${SW_HIDE}
  GetDlgItem $0 $HWNDPARENT 3
  EnableWindow $0 0
  nsDialogs::Show
FunctionEnd

Function FinishLeave
  ${NSD_GetState} $LaunchCheckbox $0
  ${If} $0 == ${BST_CHECKED}
    ClearErrors
    Exec '"$INSTDIR\PrintScan.exe"'
    ${If} ${Errors}
      MessageBox MB_OK|MB_ICONINFORMATION "程序已安装，请稍后使用桌面快捷方式打开。"
    ${EndIf}
  ${EndIf}
FunctionEnd
