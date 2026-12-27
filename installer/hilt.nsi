; Builds the Hilt setup file. Run with: makensis -DVERSION=1.0.4 -DSOURCE=<publish folder> -DOUTPUT=<file> hilt.nsi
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
  ; Also when another folder is given on the command line: only here may nobody but an administrator change the files.
  StrCpy $INSTDIR "$PROGRAMFILES64\Hilt"
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Hilt needs 64-bit Windows." /SD IDOK
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "Hilt needs Windows 10 or 11." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

Function un.onInit
  ; The uninstaller deletes files, so it does not take another folder from the command line either.
  StrCpy $INSTDIR "$PROGRAMFILES64\Hilt"
FunctionEnd

!macro Fail MESSAGE
  MessageBox MB_ICONSTOP "${MESSAGE}" /SD IDOK
  SetErrorLevel 2
  Abort "${MESSAGE}"
!macroend

; Closes Hilt, and goes on only when its file is free. Windows keeps the file of a running program locked, so this
; also works when an older or damaged Hilt gives a wrong answer.
!macro CloseHilt
  ${If} ${FileExists} "$INSTDIR\Hilt.exe"
    ExecWait '"$INSTDIR\Hilt.exe" --quit'
    StrCpy $1 0
    ${Do}
      ClearErrors
      FileOpen $2 "$INSTDIR\Hilt.exe" a
      ${IfNot} ${Errors}
        FileClose $2
        ${ExitDo}
      ${EndIf}
      IntOp $1 $1 + 1
      ${If} $1 > 40
        !insertmacro Fail "Hilt is still running. Quit it from the tray and try again."
      ${EndIf}
      Sleep 250
    ${Loop}
  ${EndIf}
!macroend

Section
  SetRegView 64
  SetShellVarContext all
  !insertmacro CloseHilt
  SetOutPath "$INSTDIR"
  ; The program goes first: if it cannot be replaced, the old one is still complete.
  ClearErrors
  File "${SOURCE}\*.exe"
  ${If} ${Errors}
    !insertmacro Fail "Hilt.exe could not be replaced. Restart the laptop and run this setup again."
  ${EndIf}
  Delete "$INSTDIR\*.dll"
  File "${SOURCE}\*.dll"
  File "/oname=Font license.txt" "..\src\Hilt.App\Assets\Fonts\OFL.txt"
  ${If} ${Errors}
    !insertmacro Fail "Some files could not be replaced. Restart the laptop and run this setup again."
  ${EndIf}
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
  !insertmacro CloseHilt
  ; Fails harmlessly when "Start with Windows" was never switched on.
  nsExec::Exec '"$SYSDIR\schtasks.exe" /delete /f /tn Hilt'
  Delete "$SMPROGRAMS\Hilt.lnk"
  Delete "$INSTDIR\*.exe"
  Delete "$INSTDIR\*.dll"
  Delete "$INSTDIR\Font license.txt"
  Delete "$INSTDIR\startup-task.xml"
  RMDir /r "$INSTDIR\Data"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTALL}"
SectionEnd
