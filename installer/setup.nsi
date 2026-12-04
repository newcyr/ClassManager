; 班级管理小师 - NSIS 安装脚本（可在 Linux/Windows 交叉编译）
; 编译：makensis installer/setup.nsi
Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"

!define APP_NAME "班级管理小师"
!define APP_VERSION "1.3.0"
!define APP_EXE "ClassManager.exe"
!define APP_PUBLISHER "newcyr"
!define APP_URL "https://newcyr.github.io/class/kj.html"

Name "${APP_NAME}"
OutFile "..\release\ClassManagerSetup.exe"
InstallDir "$LOCALAPPDATA\Programs\ClassManager"
InstallDirRegKey HKCU "Software\ClassManager" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64
CRCCheck on
XPStyle on

VIProductVersion "1.3.0.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=2052 "FileDescription" "${APP_NAME} 安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "1.3.0.0"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Copyright (C) 2026 Chen Yun ran"

!define MUI_ABORTWARNING
!define MUI_ICON "..\assets\icon.ico"
!define MUI_UNICON "..\assets\icon.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--tray"
!define MUI_FINISHPAGE_RUN_TEXT "立即运行 ${APP_NAME}（后台托盘）"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

Var SeewoSnapshotSelected

!define SECNAME_MAIN "主程序（必需）"
!define SECNAME_SEEWO "对当前希沃白板5进行采样快照"
!define SECNAME_DESKTOP "创建桌面快捷方式"

LangString DESC_MAIN 2052 "安装班级管理小师主程序、开机自启与开始菜单快捷方式。"
LangString DESC_SEEWO 2052 "安装过程中对当前希沃白板5的安装目录与数据目录打包快照。下课后将静默监听屏幕，在下一节课前自动恢复快照并登录。取消勾选则不采样，并默认关闭希沃自动登录。"
LangString DESC_DESKTOP 2052 "在桌面创建快捷方式。"

; 升级安装前先结束正在运行的程序，避免文件占用
Function .onInit
  nsExec::ExecToLog 'taskkill /IM ${APP_EXE} /F'
  StrCpy $SeewoSnapshotSelected "0"
FunctionEnd

Section "${SECNAME_MAIN}" SEC_MAIN
  SectionIn RO
  SetOutPath "$INSTDIR"
  File /r "../build/publish/*"

  SetOutPath "$INSTDIR\docs"
  File /r "../docs/*"

  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\使用说明（在线）.lnk" "${APP_URL}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\课程表 JSON 说明.lnk" "$INSTDIR\docs\sdk.md"

  WriteRegStr HKCU "Software\ClassManager" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "ClassManager" '"$INSTDIR\${APP_EXE}" --tray'

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager" "InstallLocation" "$INSTDIR"
  WriteUninstaller "$INSTDIR\uninstall.exe"
SectionEnd

Section "${SECNAME_SEEWO}" SEC_SEEWO
  StrCpy $SeewoSnapshotSelected "1"
SectionEnd

Section "${SECNAME_DESKTOP}" SEC_DESKTOP
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
SectionEnd

; 隐藏的收尾段：根据采样选择写入配置
Section "-收尾"
  ${If} $SeewoSnapshotSelected == "1"
    DetailPrint "正在采样希沃白板5，请稍候…"
    ExecWait '"$INSTDIR\${APP_EXE}" --install-seewo-snapshot'
  ${Else}
    ExecWait '"$INSTDIR\${APP_EXE}" --disable-seewo-login'
  ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_MAIN} $(DESC_MAIN)
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_SEEWO} $(DESC_SEEWO)
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_DESKTOP} $(DESC_DESKTOP)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  nsExec::ExecToLog 'taskkill /IM ${APP_EXE} /F'
  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\uninstall.exe"
  RMDir /r "$INSTDIR\assets"
  RMDir /r "$INSTDIR\docs"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\使用说明（在线）.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\课程表 JSON 说明.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"
  Delete "$DESKTOP\${APP_NAME}.lnk"

  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "ClassManager"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ClassManager"
  DeleteRegKey HKCU "Software\ClassManager"
SectionEnd
