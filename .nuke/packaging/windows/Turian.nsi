Unicode true
!include "WinMessages.nsh"

Name "Turian"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\Turian"
RequestExecutionLevel user

Page directory
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

; Studio and the CLI are framework-dependent and compile user projects, so they need the .NET 11 SDK.
Function .onInit
  FindFirst $0 $1 "$PROGRAMFILES64\dotnet\sdk\11.*"
  FindClose $0
  StrCmp $1 "" 0 sdkFound
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "Turian needs the .NET 11 SDK, which was not found.$\r$\n$\r$\nOpen the download page now? Installation continues either way." /SD IDNO IDNO sdkFound
    ExecShell "open" "https://dotnet.microsoft.com/download/dotnet/11.0"
  sdkFound:
FunctionEnd

Section "Turian" SecMain
  ClearErrors
  SetOutPath "$INSTDIR\Gaya"
  IfErrors installFailed

  GetTempFileName $R0 "$INSTDIR\Gaya"
  IfErrors installFailed
  Delete "$R0"
  CreateDirectory "$R0"
  IfErrors installFailed

  IfFileExists "$INSTDIR\Gaya\${VERSION}\*.*" versionReady
    SetOutPath "$R0\payload"
    File /r "${SOURCE_DIR}\${VERSION}\*"
    IfErrors installFailed
    SetOutPath "$INSTDIR\Gaya"
    Rename "$R0\payload" "$INSTDIR\Gaya\${VERSION}"
    IfErrors installFailed
  versionReady:
  SetOutPath "$R0"
  File "${SOURCE_DIR}\turian-cli.exe"
  File "${SOURCE_DIR}\turian-studio.exe"
  IfErrors installFailed
  SetOutPath "$INSTDIR\Gaya"
  StrCpy $R2 "turian-cli.exe"
  Call ReplaceLauncher
  IfErrors installFailed
  StrCpy $R2 "turian-studio.exe"
  Call ReplaceLauncher
  IfErrors installFailed

  FileOpen $R1 "$R0\install.json" w
  IfErrors installFailed
  FileWrite $R1 '{$\"method$\":$\"setup$\"}$\n'
  FileClose $R1
  IfErrors installFailed
  FileOpen $R1 "$R0\current" w
  IfErrors installFailed
  FileWrite $R1 "${VERSION}$\n"
  FileClose $R1
  IfErrors installFailed
  ; MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH
  System::Call 'kernel32::MoveFileExW(w "$R0\install.json", w "$INSTDIR\Gaya\install.json", i 9) i.r2'
  StrCmp $2 0 installFailed
  System::Call 'kernel32::MoveFileExW(w "$R0\current", w "$INSTDIR\Gaya\current", i 9) i.r2'
  StrCmp $2 0 installFailed
  RMDir "$R0"

  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\Turian"
  CreateShortcut "$SMPROGRAMS\Turian\Turian Studio.lnk" "$INSTDIR\Gaya\turian-studio.exe"
  CreateShortcut "$SMPROGRAMS\Turian\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "DisplayName" "Turian"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "Publisher" "MASS4"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "DisplayIcon" "$INSTDIR\Gaya\turian-studio.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian" "NoRepair" 1
  IfFileExists "$INSTDIR\turian-studio.exe" retireLegacy
  IfFileExists "$INSTDIR\turian-cli.exe" 0 addPath
  retireLegacy:
    StrCpy $0 "remove"
    StrCpy $3 "$INSTDIR"
    Call UpdateUserPath
    ClearErrors
    Delete "$INSTDIR\turian-cli.exe"
    Delete "$INSTDIR\turian-studio.exe"
    IfErrors addPath
    IfFileExists "$INSTDIR\lib\Turian.Editor.Studio.dll" 0 addPath
    RMDir /r "$INSTDIR\lib"
  addPath:
  StrCpy $0 "add"
  StrCpy $3 "$INSTDIR\Gaya"
  Call UpdateUserPath
  Goto installDone

  installFailed:
    SetOutPath "$INSTDIR"
    StrCmp $R0 "" +2
    RMDir /r "$R0"
    SetErrorLevel 1
    Abort "Could not install Turian ${VERSION}."
  installDone:
SectionEnd

; An open image can often be renamed even when it cannot be replaced. Keep the previous
; executable outside the staging directory so it survives cleanup if restoring it fails.
Function ReplaceLauncher
  System::Call 'kernel32::MoveFileExW(w "$R0\$R2", w "$INSTDIR\Gaya\$R2", i 9) i.r2'
  StrCmp $2 0 0 replaced
  System::Call 'kernel32::MoveFileExW(w "$INSTDIR\Gaya\$R2", w "$R0-$R2.previous", i 8) i.r2'
  StrCmp $2 0 replaceFailed
  System::Call 'kernel32::MoveFileExW(w "$R0\$R2", w "$INSTDIR\Gaya\$R2", i 9) i.r2'
  StrCmp $2 0 0 removeBackup
  System::Call 'kernel32::MoveFileExW(w "$R0-$R2.previous", w "$INSTDIR\Gaya\$R2", i 8) i.r2'
  replaceFailed:
    SetErrors
    Return
  removeBackup:
    Delete "$R0-$R2.previous"
  replaced:
    ClearErrors
FunctionEnd

; Adds ($0 = "add") or removes ($0 = "remove") $3 in the user PATH through user-path.ps1, so turian-cli and
; turian-studio work from any terminal. NSIS strings are capped at 1024 characters and would truncate a long PATH.
; Warns instead of failing when PowerShell errors.
!macro UPDATE_USER_PATH PREFIX
Function ${PREFIX}UpdateUserPath
  InitPluginsDir
  File "/oname=$PLUGINSDIR\user-path.ps1" "user-path.ps1"
  nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\user-path.ps1" $0 "$3"'
  Pop $1
  StrCmp $1 "0" UpdateUserPathBroadcast
  MessageBox MB_OK|MB_ICONEXCLAMATION "Could not update the user PATH ($1). Please $0 $3 manually." /SD IDOK
  Return
UpdateUserPathBroadcast:
  SendMessage ${HWND_BROADCAST} ${WM_SETTINGCHANGE} 0 "STR:Environment" /TIMEOUT=5000
FunctionEnd
!macroend

!insertmacro UPDATE_USER_PATH ""
!insertmacro UPDATE_USER_PATH "un."

Section "Uninstall"
  StrCpy $0 "remove"
  StrCpy $3 "$INSTDIR\Gaya"
  Call un.UpdateUserPath
  Delete "$SMPROGRAMS\Turian\Turian Studio.lnk"
  Delete "$SMPROGRAMS\Turian\Uninstall.lnk"
  RMDir "$SMPROGRAMS\Turian"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Turian"
  RMDir /r "$INSTDIR"
SectionEnd
