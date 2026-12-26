; Builds the Hilt setup file. Run with: makensis -DVERSION=1.0.0 -DSOURCE=<publish folder> -DOUTPUT=<file> hilt.nsi
Unicode true
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"

!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\Hilt"

Name "Hilt"
OutFile "${OUTPUT}"
InstallDir "$PROGRAMFILES64\Hilt"
RequestExecutionLevel admin
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Hilt"
VIAddVersionKey "FileDescription" "Hilt setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" ""

!define MUI_ICON "..\src\Hilt.App\Assets\hilt.ico"
!define MUI_UNICON "..\src\Hilt.App\Assets\hilt.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Hilt.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open Hilt"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Hilt needs 64-bit Windows." /SD IDOK
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "Hilt needs Windows 10 or 11." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

; The folder is fixed to Program Files: only there is it safe to start with Windows as administrator.
Section
  SetRegView 64
  SetShellVarContext all
  ${If} ${FileExists} "$INSTDIR\Hilt.exe"
    ExecWait '"$INSTDIR\Hilt.exe" --quit'
  ${EndIf}
  SetOutPath "$INSTDIR"
  File "${SOURCE}\*.exe"
  File "${SOURCE}\*.dll"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Hilt.lnk" "$INSTDIR\Hilt.exe"
  WriteRegStr HKLM "${UNINSTALL}" "DisplayName" "Hilt"
  WriteRegStr HKLM "${UNINSTALL}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTALL}" "DisplayIcon" "$INSTDIR\Hilt.exe"
  WriteRegStr HKLM "${UNINSTALL}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${UNINSTALL}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKLM "${UNINSTALL}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTALL}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext all
  ExecWait '"$INSTDIR\Hilt.exe" --quit'
  ; Fails harmlessly when "Start with Windows" was never switched on.
  nsExec::Exec '"$SYSDIR\schtasks.exe" /delete /f /tn Hilt'
  Delete "$SMPROGRAMS\Hilt.lnk"
  Delete "$INSTDIR\*.exe"
  Delete "$INSTDIR\*.dll"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTALL}"
SectionEnd
