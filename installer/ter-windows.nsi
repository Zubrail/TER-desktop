Unicode true
!include "MUI2.nsh"
Name "TER"
OutFile "@OUTPUT@"
InstallDir "$LOCALAPPDATA\Programs\TER"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "@VERSION@.0"
VIAddVersionKey "ProductName" "TER"
VIAddVersionKey "FileDescription" "TER per-user installer"
VIAddVersionKey "FileVersion" "@VERSION@"
VIAddVersionKey "LegalCopyright" "TER contributors"
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Russian"
LangString TERCompilerFailed ${LANG_ENGLISH} "Windows could not complete the TER safety check. No program or profile files were changed. Close this installer and report error TER-PREFLIGHT-01. Do not disable Windows security."
LangString TERCompilerFailed ${LANG_RUSSIAN} "Windows не смогла выполнить проверку безопасности TER. Файлы программы и профиля не изменены. Закройте установщик и сообщите код TER-PREFLIGHT-01. Не отключайте защиту Windows."

Var InstallLock
Var UserSid

!macro AcquireInstallLock Prefix
  System::Call 'kernel32::GetCurrentProcess() p.r0'
  System::Call 'advapi32::OpenProcessToken(p r0, i 8, *p.r1) i.r2'
  StrCmp $2 0 ${Prefix}lock_failed
  System::Call 'advapi32::GetTokenInformation(p r1, i 1, p 0, i 0, *i.r2)'
  System::Alloc $2
  Pop $3
  System::Call 'advapi32::GetTokenInformation(p r1, i 1, p r3, i r2, *i.r2) i.r4'
  StrCmp $4 0 ${Prefix}token_failed
  System::Call '*$3(p.r4)'
  System::Call 'advapi32::ConvertSidToStringSidW(p r4, *p.r5) i.r4'
  StrCmp $4 0 ${Prefix}token_failed
  System::Call '*$5(&w${NSIS_MAX_STRLEN}.r6)'
  StrCpy $UserSid $6
  System::Call 'kernel32::LocalFree(p r5)'
  System::Free $3
  System::Call 'kernel32::CloseHandle(p r1)'
  System::Call 'kernel32::CreateMutexW(p 0, i 1, w "Global\TER-Installer-$UserSid") p.r0 ?e'
  Pop $1
  StrCmp $0 0 ${Prefix}lock_failed
  StrCpy $InstallLock $0
  IntCmp $1 183 ${Prefix}lock_conflict
  Goto ${Prefix}lock_ok
 ${Prefix}token_failed:
  System::Free $3
  System::Call 'kernel32::CloseHandle(p r1)'
 ${Prefix}lock_failed:
  MessageBox MB_OK|MB_ICONEXCLAMATION "The Windows installation lock could not be acquired. Nothing was changed."
  Abort
 ${Prefix}lock_conflict:
  System::Call 'kernel32::CloseHandle(p $InstallLock)'
  MessageBox MB_OK|MB_ICONEXCLAMATION "Another TER installer or updater is running. Close it before continuing."
  Abort
 ${Prefix}lock_ok:
!macroend

!macro CheckAppClosed Prefix
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Global\TER-App-$UserSid") p.r0'
  StrCmp $0 0 ${Prefix}app_closed
  System::Call 'kernel32::CloseHandle(p r0)'
  MessageBox MB_OK|MB_ICONEXCLAMATION "Close TER, including its tray icon, before continuing."
  Abort
 ${Prefix}app_closed:
!macroend

Function .onInit
  ; Select the supported user UI language before any safety dialog.
  System::Call 'kernel32::GetUserDefaultUILanguage() i.r0'
  IntOp $0 $0 & 0x3ff
  StrCmp $0 25 0 +2
  StrCpy $LANGUAGE ${LANG_RUSSIAN}
  SetShellVarContext current
  !insertmacro AcquireInstallLock "install_"
  !insertmacro CheckAppClosed "install_"
FunctionEnd

Section "TER"
  ; Fixed per-user program path. No directory picker can target the profile/root.
  IfFileExists "$INSTDIR.pending\." blocked
  IfFileExists "$INSTDIR.pending" blocked
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "@CLEANUP@"
    System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", w "$PLUGINSDIR\cleanup-previous.ps1")'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", p 0)'
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "& ([scriptblock]::Create([IO.File]::ReadAllText($$env:TER_INSTALLER_SCRIPT)))"'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", p 0)'
  Pop $0
  Pop $1
  StrCmp $0 0 previous_clean
  StrCpy $2 $1 29
  StrCmp $2 "TER_PREFLIGHT_COMPILER_FAILED" compiler_failed
  MessageBox MB_OK|MB_ICONEXCLAMATION "Previous program files could not be verified and were retained:$\r$\n$1"
  Abort
 compiler_failed:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERCompilerFailed)"
  Abort
 previous_clean:
  IfFileExists "$INSTDIR\*" 0 stage
  ReadRegStr $1 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "InstallLocation"
  StrCmp $1 "$INSTDIR" stage
  MessageBox MB_OK|MB_ICONEXCLAMATION "An unmanaged installation exists in $INSTDIR. Move that program folder first. Your profile is stored separately and must be kept."
  Abort
 blocked:
  MessageBox MB_OK|MB_ICONEXCLAMATION "A previous installation or rollback folder needs review: $INSTDIR.pending / $INSTDIR.previous. Nothing was deleted."
  Abort
 stage:
  ClearErrors
  SetOutPath "$INSTDIR.pending"
  File /r "@PAYLOAD@/*"
  WriteUninstaller "$INSTDIR.pending\Uninstall.exe"
  IfErrors failed
  IfFileExists "$INSTDIR\*" 0 promote
  ClearErrors
  Rename "$INSTDIR" "$INSTDIR.previous"
  IfErrors failed
 promote:
  ClearErrors
  Rename "$INSTDIR.pending" "$INSTDIR"
  IfErrors rollback
  ; Uninstaller lives outside the replaceable updater payload.
  ClearErrors
  CreateDirectory "$LOCALAPPDATA\TER-Installer"
  IfErrors postfailed
  IfFileExists "$LOCALAPPDATA\TER-Installer\Uninstall.exe" 0 copy_new_uninstaller
  CopyFiles /SILENT "$LOCALAPPDATA\TER-Installer\Uninstall.exe" "$PLUGINSDIR"
  IfErrors postfailed
 copy_new_uninstaller:
  CopyFiles /SILENT "$INSTDIR\Uninstall.exe" "$LOCALAPPDATA\TER-Installer"
  IfErrors postfailed
  IfFileExists "$LOCALAPPDATA\TER-Installer\Uninstall.exe" 0 postfailed
  Delete "$INSTDIR\Uninstall.exe"
  IfErrors postfailed
  CreateDirectory "$SMPROGRAMS\TER"
  CreateShortcut "$SMPROGRAMS\TER\TER.lnk" "$INSTDIR\TER.exe"
  CreateShortcut "$DESKTOP\TER.lnk" "$INSTDIR\TER.exe"
  IfErrors postfailed
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "DisplayName" "TER"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "DisplayVersion" "@VERSION@"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "Publisher" "TeRMiTuS"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "DisplayIcon" "$INSTDIR\TER.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "UninstallString" '$\"$LOCALAPPDATA\TER-Installer\Uninstall.exe$\"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "NoRepair" 1
  IfErrors postfailed
  ; Keep the previous program folder as an explicit rollback copy; never erase
  ; unknown files. A later installer preflights its approved manifest before cleanup.
  Goto done
 postfailed:
  Rename "$INSTDIR" "$INSTDIR.pending"
  IfFileExists "$PLUGINSDIR\Uninstall.exe" 0 rollback
  CopyFiles /SILENT "$PLUGINSDIR\Uninstall.exe" "$LOCALAPPDATA\TER-Installer"
 rollback:
  Rename "$INSTDIR.previous" "$INSTDIR"
 failed:
  MessageBox MB_OK|MB_ICONSTOP "Installation failed. The previous program was restored where possible. Staging files were retained for review; your profile was not touched."
  SetErrorLevel 1
  Abort
 done:
SectionEnd

Function un.onInit
  System::Call 'kernel32::GetUserDefaultUILanguage() i.r0'
  IntOp $0 $0 & 0x3ff
  StrCmp $0 25 0 +2
  StrCpy $LANGUAGE ${LANG_RUSSIAN}
  SetShellVarContext current
  !insertmacro AcquireInstallLock "uninstall_"
  !insertmacro CheckAppClosed "uninstall_"
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\TER"
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "@CLEANUP@"
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", w "$PLUGINSDIR\cleanup-previous.ps1")'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", w "1")'
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "& ([scriptblock]::Create([IO.File]::ReadAllText($$env:TER_INSTALLER_SCRIPT)))"'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", p 0)'
  Pop $0
  Pop $1
  StrCmp $0 0 paths_safe
  StrCpy $2 $1 29
  StrCmp $2 "TER_PREFLIGHT_COMPILER_FAILED" un_compiler_failed
  MessageBox MB_OK|MB_ICONEXCLAMATION "Uninstall path could not be verified and was retained:$\r$\n$1"
  Abort
 un_compiler_failed:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERCompilerFailed)"
  Abort
 paths_safe:
FunctionEnd

Section "Uninstall"
  ; Deliberately never recursively remove folders or touch TeRMiTuS profile.
@DELETE_PAYLOAD@
  Delete "$INSTDIR\ter-owned-files.json"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$DESKTOP\TER.lnk"
  Delete "$SMPROGRAMS\TER\TER.lnk"
  RMDir "$SMPROGRAMS\TER"
  Delete "$LOCALAPPDATA\TER-Installer\Uninstall.exe"
  RMDir "$LOCALAPPDATA\TER-Installer"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER"
SectionEnd
