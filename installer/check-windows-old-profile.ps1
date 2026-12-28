# Actual approved public baseline startup -> actual reviewed setup -> new startup, synthetic data only.
param([Parameter(Mandatory=$true)][string]$Setup,
      [Parameter(Mandatory=$true)][string]$OldZip,
      [ValidateSet("0.6.6", "0.7.5", "0.8.5")][string]$OldVersion = "0.6.6")
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Requires ephemeral GitHub-hosted Windows runner and Windows PowerShell5.1'
}
$profile = Join-Path $env:LOCALAPPDATA 'TeRMiTuS'
$program = Join-Path $env:LOCALAPPDATA 'Programs\TER'
$external = Join-Path $env:LOCALAPPDATA 'TER-Installer'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TER'
$oldRoot = Join-Path $env:RUNNER_TEMP ('ter-public-profile-gate-' + $OldVersion)
$helper = Join-Path $PSScriptRoot 'check-windows-old-profile.py'
$oldProcess = $null
$newProcess = $null
function Check([bool]$condition, [string]$message) { if (!$condition) { throw $message } }
function Probe([string]$mode) {
    & python3 $helper $mode $profile
    return $LASTEXITCODE -eq 0
}
function Stop-Owned($process, [string]$expectedExe) {
    if (!$process) { return }
    $process.Refresh()
    if ($process.HasExited) { return }
    $actual = Get-Process -Id $process.Id
    Check ($actual.Path -eq $expectedExe) 'Owned process identity changed; refusing termination'
    # Normal app Close hides to tray. Stop only this disposable test's exact PID tree.
    & taskkill.exe /PID $process.Id /T /F | Out-Null
    Check ($process.WaitForExit(15000)) 'Owned test process did not stop'
}
function Start-And-Wait([string]$exe, [string]$mode) {
    $process = Start-Process -FilePath $exe -WorkingDirectory ([IO.Path]::GetDirectoryName($exe)) -PassThru
    try {
        $until = [DateTime]::UtcNow.AddSeconds(60)
        do {
            $process.Refresh()
            Check (!$process.HasExited) 'Exact application exited before startup acceptance'
            if ((Probe $mode) -and $process.MainWindowHandle -ne [IntPtr]::Zero) {
                Start-Sleep -Seconds 2
                $process.Refresh()
                Check (!$process.HasExited) 'Application failed immediately after startup'
                return $process
            }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $until)
        throw 'Application startup/schema/manual profile readiness timed out'
    } catch { Stop-Owned $process $exe; throw }
}
try {
    foreach ($path in @($profile,$program,$external,$registry,$oldRoot)) {
        Check (!(Test-Path -LiteralPath $path)) 'Runner is not pristine; refusing existing TER state'
    }
    $approvedOld = @{ '0.6.6' = '18c622ce4969950dc18545771b309f00f8d24792018c43f37132478d8b23377e'; '0.7.5' = 'f8f317143425aaa81e7f1b1fcea416e79d34ff22b4cab7e2c10ceb97fa6b66ee'; '0.8.5' = '6a8ce83daecacd20a46cd10a148262f6ff974184705b22ab8d88fa496b81e76d' }
    Check ($approvedOld.ContainsKey($OldVersion)) 'Unapproved old public baseline'
    Check ((Get-FileHash -LiteralPath $OldZip).Hash -eq $approvedOld[$OldVersion]) 'Old public ZIP hash mismatch'
    Expand-Archive -LiteralPath $OldZip -DestinationPath $oldRoot
    $oldExe = Join-Path $oldRoot 'TER\TER.exe'
    Check (Test-Path -LiteralPath (Join-Path $oldRoot 'TER\NotStoreConfigHere.txt')) 'Missing old shared-profile marker'
    & python3 $helper prepare $profile
    Check ($LASTEXITCODE -eq 0) 'Could not prepare isolated synthetic settings'
    $oldProcess = Start-And-Wait $oldExe 'ready'
    Stop-Owned $oldProcess $oldExe
    & python3 $helper seed $profile
    Check ($LASTEXITCODE -eq 0) 'Could not seed actual old-created SQLite schema'
    $oldProcess = Start-And-Wait $oldExe 'generated'
    Stop-Owned $oldProcess $oldExe
    Check (Probe 'verify') 'Old public application did not preserve its synthetic manual profile'
    Write-Output 'PASS: exact approved public baseline bootstrap created schema and loaded the TEST-NET manual profile'
    $db = Join-Path $profile 'guiConfigs\guiNDB.db'
    $before = (Get-FileHash -LiteralPath $db).Hash
    $install = Start-Process -FilePath $Setup -ArgumentList '/S' -PassThru
    Check ($install.WaitForExit(90000)) 'Reviewed installer timed out'
    $install.Refresh()
    Check ($install.ExitCode -eq 0) 'Reviewed installer failed'
    Check ((Get-FileHash -LiteralPath $db).Hash -eq $before) 'Installer changed legacy SQLite data'
    Check (Probe 'verify') 'Profile/settings changed during installation'
    # Require new generation, not a stale core config left by the old binary.
    Remove-Item -LiteralPath (Join-Path $profile 'binConfigs\config.json')
    $newExe = Join-Path $program 'TER.exe'
    $newProcess = Start-And-Wait $newExe 'generated'
    Stop-Owned $newProcess $newExe
    Check (Probe 'verify') 'New application lost the old manual profile/settings'
    Write-Output 'PASS: exact new installed application bootstrapped and loaded the old manual profile/settings'
    Write-Output 'SCOPE: ordinary process/window creation + real schema/config/core generation; no rendered UI, Telegram, TUN, SmartScreen or UAC acceptance'
    Write-Output 'NETWORK: ordinary startup update/geo GETs may occur; no firewall changes, credentials, subscription, trial or payment actions'
} finally {
    if ($oldProcess) { Stop-Owned $oldProcess (Join-Path $oldRoot 'TER\TER.exe') }
    if ($newProcess) { Stop-Owned $newProcess (Join-Path $program 'TER.exe') }
}
