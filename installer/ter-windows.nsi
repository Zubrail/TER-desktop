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

LangString TERLockFailed ${LANG_ENGLISH} "The Windows installation lock could not be acquired. Nothing was changed."
LangString TERLockFailed ${LANG_RUSSIAN} "Не удалось получить блокировку установки Windows. Ничего не изменено."
LangString TERLockConflict ${LANG_ENGLISH} "Another TER installer or updater is running. Close it before continuing."
LangString TERLockConflict ${LANG_RUSSIAN} "Уже запущен другой установщик или обновление TER. Закройте его перед продолжением."
LangString TERCloseApp ${LANG_ENGLISH} "Close TER, including its tray icon, before continuing."
LangString TERCloseApp ${LANG_RUSSIAN} "Перед продолжением закройте TER, в том числе через значок в области уведомлений."
LangString TERPreviousUnsafe ${LANG_ENGLISH} "Previous program files could not be verified and were retained:$\r$\n$1"
LangString TERPreviousUnsafe ${LANG_RUSSIAN} "Не удалось проверить файлы предыдущей программы. Они сохранены:$\r$\n$1"
LangString TERUnmanaged ${LANG_ENGLISH} "An unmanaged installation exists in $INSTDIR. Move that program folder first. Your profile is stored separately and must be kept."
LangString TERUnmanaged ${LANG_RUSSIAN} "В $INSTDIR находится установка, не зарегистрированная этим установщиком. Сначала переместите эту папку программы. Профиль хранится отдельно — его необходимо сохранить."
LangString TERRetainedFolders ${LANG_ENGLISH} "A previous installation or rollback folder needs review: $INSTDIR.pending / $INSTDIR.previous. Nothing was deleted."
LangString TERRetainedFolders ${LANG_RUSSIAN} "Необходимо проверить папку предыдущей установки или восстановления: $INSTDIR.pending / $INSTDIR.previous. Ничего не удалено."
LangString TERInstallFailed ${LANG_ENGLISH} "Installation failed at TER-INSTALL-$InstallStage. Staging files were retained for review; your profile was not touched. An earlier installation may need recovery.$RecoveryReceipt"
LangString TERInstallFailed ${LANG_RUSSIAN} "Установка не завершена: TER-INSTALL-$InstallStage. Подготовленные файлы сохранены для проверки; профиль не изменён. Предыдущей установке может потребоваться восстановление.$RecoveryReceipt"
LangString TERUninstallUnsafe ${LANG_ENGLISH} "Uninstall path could not be verified and was retained:$\r$\n$1"
LangString TERUninstallUnsafe ${LANG_RUSSIAN} "Не удалось проверить путь удаления. Файлы сохранены:$\r$\n$1"
LangString TERUninstallRecovery ${LANG_ENGLISH} "TER-UNINSTALL-RECOVERY-INCOMPLETE: retained files require review"
LangString TERUninstallRecovery ${LANG_RUSSIAN} "TER-UNINSTALL-RECOVERY-INCOMPLETE: необходимо проверить сохранённые файлы"
LangString TERUninstallFailed ${LANG_ENGLISH} "TER uninstall could not finish. The Apps entry and remaining files may require review. Your profile was not touched.$RecoveryReceipt"
LangString TERUninstallFailed ${LANG_RUSSIAN} "Удаление TER не завершено. Может потребоваться проверка записи в списке приложений и оставшихся файлов. Профиль не изменён.$RecoveryReceipt"

Var InstallLock
Var UserSid
Var InstallStage
Var HadPrevious
Var RecoveryFailed
Var RecoveryReceipt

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
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERLockFailed)" /SD IDOK
  Abort
 ${Prefix}lock_conflict:
  System::Call 'kernel32::CloseHandle(p $InstallLock)'
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERLockConflict)" /SD IDOK
  Abort
 ${Prefix}lock_ok:
!macroend

!macro CheckAppClosed Prefix
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Global\TER-App-$UserSid") p.r0'
  StrCmp $0 0 ${Prefix}app_closed
  System::Call 'kernel32::CloseHandle(p r0)'
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERCloseApp)" /SD IDOK
  Abort
 ${Prefix}app_closed:
!macroend

!macro RegistrationState Mode Failure
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_MODE", w "${Mode}")'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_ROOT", w "$PLUGINSDIR")'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", w "$PLUGINSDIR\cleanup-previous.ps1")'
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "& ([scriptblock]::Create([IO.File]::ReadAllText($$env:TER_INSTALLER_SCRIPT)))"'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_MODE", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_ROOT", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", p 0)'
  Pop $0
  Pop $1
  StrCmp $0 0 +2
  Goto ${Failure}
!macroend

Function .onInit
  ; Command-line /D cannot redirect a per-user fixed-path installer.
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\TER"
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
  ; Caller environment must not select a privileged internal script mode.
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_MODE", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_ROOT", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", p 0)'
    System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", w "$PLUGINSDIR\cleanup-previous.ps1")'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", p 0)'
  nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "& ([scriptblock]::Create([IO.File]::ReadAllText($$env:TER_INSTALLER_SCRIPT)))"'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_SCRIPT", p 0)'
  Pop $0
  Pop $1
  StrCmp $0 0 previous_clean
  StrCpy $2 $1 29
  StrCmp $2 "TER_PREFLIGHT_COMPILER_FAILED" compiler_failed
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERPreviousUnsafe)" /SD IDOK
  Abort
 compiler_failed:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERCompilerFailed)" /SD IDOK
  Abort
 previous_clean:
  IfFileExists "$INSTDIR\*" 0 stage
  ReadRegStr $1 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER" "InstallLocation"
  StrCmp $1 "$INSTDIR" stage
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERUnmanaged)" /SD IDOK
  Abort
 blocked:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERRetainedFolders)" /SD IDOK
  Abort
 stage:
  StrCpy $HadPrevious 0
  StrCpy $RecoveryFailed 0
  StrCpy $InstallStage "snapshot-registration"
  !insertmacro RegistrationState "snapshot" failed
  StrCpy $InstallStage "extract"
  ClearErrors
  SetOutPath "$INSTDIR.pending"
  File /r "@PAYLOAD@/*"
  IfErrors failed
  StrCpy $InstallStage "write-uninstaller"
  WriteUninstaller "$INSTDIR.pending\Uninstall.exe"
  IfErrors failed
  CopyFiles /SILENT "$INSTDIR.pending\Uninstall.exe" "$PLUGINSDIR"
  IfErrors failed
  ; Windows holds the process current directory open: leave staging before rename.
  StrCpy $InstallStage "leave-staging"
  SetOutPath "$PLUGINSDIR"
  IfErrors failed
  IfFileExists "$INSTDIR\*" 0 promote
  ClearErrors
  StrCpy $InstallStage "backup-program"
  Rename "$INSTDIR" "$INSTDIR.previous"
  IfErrors failed
  StrCpy $HadPrevious 1
 promote:
  StrCpy $InstallStage "promote-program"
  ClearErrors
  Rename "$INSTDIR.pending" "$INSTDIR"
  IfErrors rollback
  StrCpy $InstallStage "register-program"
  ; Uninstaller lives outside the replaceable updater payload.
  ClearErrors
  CreateDirectory "$LOCALAPPDATA\TER-Installer"
  IfErrors postfailed
  CopyFiles /SILENT "$INSTDIR\Uninstall.exe" "$LOCALAPPDATA\TER-Installer"
  IfErrors postfailed
  IfFileExists "$LOCALAPPDATA\TER-Installer\Uninstall.exe" 0 postfailed
  Delete "$INSTDIR\Uninstall.exe"
  IfErrors postfailed
  ; Shortcut working directories must survive after the installer exits.
  SetOutPath "$INSTDIR"
  IfErrors postfailed
  CreateDirectory "$SMPROGRAMS\TER"
  CreateShortcut "$SMPROGRAMS\TER\TER.lnk" "$INSTDIR\TER.exe"
  CreateShortcut "$DESKTOP\TER.lnk" "$INSTDIR\TER.exe"
  IfErrors postfailed
  SetOutPath "$PLUGINSDIR"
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
  ; Registration and program recovery are independent best-effort operations.
  ClearErrors
  SetOutPath "$PLUGINSDIR"
  IfErrors staging_restore_failed
  Rename "$INSTDIR" "$INSTDIR.pending"
  IfErrors 0 registration_restore
 staging_restore_failed:
  StrCpy $RecoveryFailed 1
 registration_restore:
  !insertmacro RegistrationState "restore" registration_restore_failed
  Goto rollback
 registration_restore_failed:
  StrCpy $RecoveryFailed 1
 rollback:
  StrCmp $HadPrevious 1 0 recovery_result
  ClearErrors
  SetOutPath "$PLUGINSDIR"
  IfErrors program_restore_failed
  Rename "$INSTDIR.previous" "$INSTDIR"
  IfErrors 0 recovery_result
 program_restore_failed:
  StrCpy $RecoveryFailed 1
 recovery_result:
  StrCmp $RecoveryFailed 1 0 failed
  StrCpy $InstallStage "recovery-incomplete"
  !insertmacro RegistrationState "retain" install_receipt_result
 install_receipt_result:
  StrCpy $RecoveryReceipt "$\r$\n$1"
 failed:
  MessageBox MB_OK|MB_ICONSTOP "$(TERInstallFailed)" /SD IDOK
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
  ; Caller environment must not select a privileged internal script mode.
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_MODE", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_STATE_ROOT", p 0)'
  System::Call 'kernel32::SetEnvironmentVariableW(w "TER_INSTALLER_VALIDATE_ONLY", p 0)'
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
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERUninstallUnsafe)" /SD IDOK
  Abort
 un_compiler_failed:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(TERCompilerFailed)" /SD IDOK
  Abort
 paths_safe:
FunctionEnd

Section "Uninstall"
  ; Full approved ownership/hash preflight completed in un.onInit.
  ; Deliberately never recursively remove folders or touch TeRMiTuS profile.
  !insertmacro RegistrationState "snapshot" uninstall_report
  ClearErrors
  CopyFiles /SILENT "$INSTDIR\ter-owned-files.json" "$PLUGINSDIR"
  IfErrors uninstall_failed
@DELETE_PAYLOAD@
  IfFileExists "$DESKTOP\TER.lnk" 0 +3
  Delete "$DESKTOP\TER.lnk"
  IfErrors uninstall_failed
  IfFileExists "$SMPROGRAMS\TER\TER.lnk" 0 +3
  Delete "$SMPROGRAMS\TER\TER.lnk"
  IfErrors uninstall_failed
  IfFileExists "$SMPROGRAMS\TER\." 0 +3
  RMDir "$SMPROGRAMS\TER"
  IfErrors uninstall_failed
  IfFileExists "$LOCALAPPDATA\TER-Installer\Uninstall.exe" 0 +3
  Delete "$LOCALAPPDATA\TER-Installer\Uninstall.exe"
  IfErrors uninstall_failed
  ; Retained recovery receipts and unknown metadata are intentionally preserved.
  ; Removing the exact owned uninstaller succeeded; its parent may remain.
  IfErrors uninstall_failed
  IfFileExists "$INSTDIR\ter-owned-files.json" 0 +3
  Delete "$INSTDIR\ter-owned-files.json"
  IfErrors uninstall_failed
  IfFileExists "$INSTDIR\Uninstall.exe" 0 +3
  Delete "$INSTDIR\Uninstall.exe"
  IfErrors uninstall_failed
  RMDir "$INSTDIR"
  IfErrors uninstall_failed
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TER"
  IfErrors uninstall_failed
  Goto uninstall_done
 uninstall_failed:
  StrCpy $RecoveryFailed 0
  ; Missing payload files are allowed by the ownership preflight on a retry.
  ; Preserve its original manifest and restore the Apps/shortcut/uninstaller state.
  ClearErrors
  IfFileExists "$INSTDIR\ter-owned-files.json" uninstall_restore_registration
  IfFileExists "$PLUGINSDIR\ter-owned-files.json" 0 uninstall_restore_registration
  CreateDirectory "$INSTDIR"
  CopyFiles /SILENT "$PLUGINSDIR\ter-owned-files.json" "$INSTDIR"
  IfErrors 0 uninstall_restore_registration
  StrCpy $RecoveryFailed 1
 uninstall_restore_registration:
  !insertmacro RegistrationState "restore" uninstall_recovery_failed
  Goto uninstall_recovery_result
 uninstall_recovery_failed:
  StrCpy $RecoveryFailed 1
 uninstall_recovery_result:
  StrCmp $RecoveryFailed 1 0 uninstall_report
  !insertmacro RegistrationState "retain" uninstall_receipt_result
 uninstall_receipt_result:
  StrCpy $RecoveryReceipt "$\r$\n$1"
  DetailPrint "$(TERUninstallRecovery)"
 uninstall_report:
  MessageBox MB_OK|MB_ICONSTOP "$(TERUninstallFailed)" /SD IDOK
  SetErrorLevel 1
  Abort
 uninstall_done:
SectionEnd
