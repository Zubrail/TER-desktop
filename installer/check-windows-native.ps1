# Actual NSIS lifecycle, synthetic data on an ephemeral GitHub-hosted runner only.
param([Parameter(Mandatory=$true)][string]$Setup,
      [Parameter(Mandatory=$true)][string]$PayloadZip,
      [string]$ExpectedVersion=(Get-Content -Raw (Join-Path $PSScriptRoot '..\VERSION')).Trim())
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or
    $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Requires ephemeral GitHub-hosted Windows runner and Windows PowerShell 5.1'
}
$program = Join-Path $env:LOCALAPPDATA 'Programs\TER'
$external = Join-Path $env:LOCALAPPDATA 'TER-Installer\Uninstall.exe'
$profile = Join-Path $env:LOCALAPPDATA 'TeRMiTuS'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TER'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'TER.lnk'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'TER\TER.lnk'
$extract = Join-Path $env:RUNNER_TEMP 'ter-native-payload'
$sentinel = Join-Path $profile 'native-ci-synthetic.txt'
function Passed([string]$message) { Write-Output ('PASS: ' + $message) }
function Check($condition, [string]$message) { if (!$condition) { throw $message } }
function Run-Installer([string]$file, [string]$arguments, [bool]$success) {
    if ($file -eq $external) {
        # Supported NSIS _?= disables asynchronous self-copy. Execute a verified
        # runner-temp copy so deleting the registered external file remains possible.
        $copy = Join-Path $env:RUNNER_TEMP 'ter-native-uninstaller.exe'
        Copy-Item -LiteralPath $external -Destination $copy -Force
        Check ((Get-FileHash -LiteralPath $copy).Hash -eq (Get-FileHash -LiteralPath $external).Hash) 'Uninstaller copy mismatch'
        $file = $copy
        $arguments += ' _?=' + [IO.Path]::GetDirectoryName($external)
    }
    $p = Start-Process -FilePath $file -ArgumentList $arguments -PassThru
    if (!$p.WaitForExit(90000)) {
        & taskkill.exe /PID $p.Id /T /F | Out-Null
        throw 'Installer timed out; this is a failure, not acceptance'
    }
    $p.Refresh()
    if ($success) { Check ($p.ExitCode -eq 0) "Installer failed: $($p.ExitCode)" }
    else { Check ($p.ExitCode -ne 0) 'Expected installer rejection' }
}
function Profile-Intact { Check ((Get-Content -LiteralPath $sentinel -Raw) -eq 'SYNTHETIC CI PROFILE') 'Profile was changed' }
function Payload-Intact {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $extract 'TER') -File -Recurse)
    Check ($files.Count -eq 17) 'Unexpected payload member count'
    foreach ($file in $files) {
        $relative = $file.FullName.Substring((Join-Path $extract 'TER').Length + 1)
        $actual = Join-Path $program $relative
        Check (Test-Path -LiteralPath $actual -PathType Leaf) "Missing payload: $relative"
        Check ((Get-FileHash -LiteralPath $actual).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) "Changed payload: $relative"
    }
    Profile-Intact
}
function Remove-RejectedPending {
    # Exact synthetic rejected payload only; retain any unexpected extra files.
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $extract 'TER') -File -Recurse)) {
        $relative = $file.FullName.Substring((Join-Path $extract 'TER').Length + 1)
        $pendingFile = Join-Path "$program.pending" $relative
        if (Test-Path -LiteralPath $pendingFile) { Remove-Item -LiteralPath $pendingFile }
    }
    $pendingUninstaller = Join-Path "$program.pending" 'Uninstall.exe'
    if (Test-Path -LiteralPath $pendingUninstaller) { Remove-Item -LiteralPath $pendingUninstaller }
    foreach ($dir in @(Get-ChildItem -LiteralPath "$program.pending" -Directory -Recurse | Sort-Object { $_.FullName.Length } -Descending)) {
        [IO.Directory]::Delete($dir.FullName, $false)
    }
    [IO.Directory]::Delete("$program.pending", $false)
}
function Registry-Snapshot {
    $key = Get-Item -LiteralPath $registry
    $values = foreach ($name in @($key.GetValueNames() | Sort-Object)) {
        [pscustomobject]@{ name=$name; kind=$key.GetValueKind($name).ToString(); value=$key.GetValue($name) }
    }
    ConvertTo-Json -InputObject @($values) -Compress
}
function Registration-Intact {
    $r = Get-ItemProperty -LiteralPath $registry
    Check ($r.DisplayName -eq 'TER' -and $r.DisplayVersion -eq $ExpectedVersion -and $r.Publisher -eq 'TeRMiTuS') 'Apps metadata mismatch'
    Check ($r.InstallLocation -eq $program -and $r.DisplayIcon -eq "$program\TER.exe") 'Apps paths mismatch'
    Check ($r.UninstallString -eq ('"' + $external + '"') -and $r.NoModify -eq 1 -and $r.NoRepair -eq 1) 'Uninstall registration mismatch'
    Check (Test-Path -LiteralPath $external) 'Missing external uninstaller'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in @($desktop, $menu)) {
        Check (Test-Path -LiteralPath $link) 'Missing shortcut'
        $s = $shell.CreateShortcut($link)
        Check ($s.TargetPath -eq "$program\TER.exe" -and $s.WorkingDirectory -eq $program) 'Shortcut target or working directory mismatch'
    }
}
try {
    foreach ($path in @($program, "$program.pending", "$program.previous", $external, $profile, $registry, $desktop, $menu)) {
        Check (!(Test-Path -LiteralPath $path)) 'Runner is not pristine; refusing to modify existing TER state'
    }
    Expand-Archive -LiteralPath $PayloadZip -DestinationPath $extract
    New-Item -ItemType Directory -Path $profile | Out-Null
    [IO.File]::WriteAllText($sentinel, 'SYNTHETIC CI PROFILE')
    $override = Join-Path $env:RUNNER_TEMP 'ter-disallowed-custom-path'
    # A caller cannot turn the embedded safety preflight into validation/restore-only mode.
    $env:TER_INSTALLER_VALIDATE_ONLY = '1'
    $env:TER_INSTALLER_STATE_MODE = 'restore'
    $env:TER_INSTALLER_STATE_ROOT = $override
    try { Run-Installer $Setup ('/S /D=' + $override) $true }
    finally {
        Remove-Item Env:TER_INSTALLER_VALIDATE_ONLY, Env:TER_INSTALLER_STATE_MODE, Env:TER_INSTALLER_STATE_ROOT -ErrorAction SilentlyContinue
    }
    Check (!(Test-Path -LiteralPath $override)) '/D escaped fixed per-user path'
    Payload-Intact; Registration-Intact
    Passed ('actual fresh install, fixed path, 17 payload hashes, HKCU, both shortcut working directories')
    # Two replacements exercise the retained previous copy and its next preflight cleanup.
    foreach ($iteration in 1..2) {
        Run-Installer $Setup '/S' $true
        Payload-Intact; Registration-Intact
    }
    Passed ('two consecutive actual reinstalls; NSIS native compiler and staging rename executed')
    # Real Desktop CreateFiles denial forces registration failure after promotion.
    # The existing Desktop shortcut is deliberately absent in this synthetic snapshot.
    Remove-Item -LiteralPath $desktop
    $desktopDirectory = [Environment]::GetFolderPath('Desktop')
    $acl = Get-Acl -LiteralPath $desktopDirectory
    $savedAcl = $acl.GetSecurityDescriptorSddlForm('All')
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $deny = New-Object Security.AccessControl.FileSystemAccessRule($sid, 'CreateFiles', 'Deny')
    $oldUninstallerHash = (Get-FileHash -LiteralPath $external).Hash
    $beforeRegistry = Registry-Snapshot
    try {
        $acl.AddAccessRule($deny)
        Set-Acl -LiteralPath $desktopDirectory -AclObject $acl
        Run-Installer $Setup '/S' $false
    } finally {
        $restoreAcl = Get-Acl -LiteralPath $desktopDirectory
        $restoreAcl.SetSecurityDescriptorSddlForm($savedAcl)
        Set-Acl -LiteralPath $desktopDirectory -AclObject $restoreAcl
    }
    Payload-Intact
    Check (!(Test-Path -LiteralPath $desktop)) 'Rollback created absent original Desktop shortcut'
    Check ((Get-FileHash -LiteralPath $external).Hash -eq $oldUninstallerHash) 'Rollback changed original external uninstaller'
    Check ((Registry-Snapshot) -ceq $beforeRegistry) 'Rollback changed typed Apps registration'
    $shell = New-Object -ComObject WScript.Shell
    $restoredMenu = $shell.CreateShortcut($menu)
    Check ($restoredMenu.TargetPath -eq "$program\TER.exe" -and $restoredMenu.WorkingDirectory -eq $program) 'Rollback changed original Start Menu shortcut'
    Check (Test-Path -LiteralPath "$program.pending") 'Failed staging was not retained'
    Remove-RejectedPending
    Run-Installer $Setup '/S' $true
    Payload-Intact; Registration-Intact
    Passed ('actual Desktop ACL failure restores old program/external uninstaller/Apps state, retains rejected staging; reinstall recovers')
    # Force failed registration restoration with a real read-sharing external lock.
    # Snapshot reads work; replacing/restoring this file cannot write while held.
    $recoveryParent = Split-Path -Parent $external
    $priorRecovery = @(Get-ChildItem -LiteralPath $recoveryParent -Directory -Filter 'Recovery-*' | ForEach-Object Name)
    $snapshotHashes = @($external, $desktop, $menu | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
    $snapshotRegistry = Registry-Snapshot
    $externalLock = [IO.File]::Open($external, 'Open', 'Read', 'Read')
    try { Run-Installer $Setup '/S' $false }
    finally { $externalLock.Dispose() }
    Payload-Intact
    Check ((Get-FileHash -LiteralPath $external).Hash -eq $snapshotHashes[0]) 'Locked external uninstaller changed'
    Check ((Registry-Snapshot) -ceq $snapshotRegistry) 'Recovery failure changed typed Apps registration'
    $newRecovery = @(Get-ChildItem -LiteralPath $recoveryParent -Directory -Filter 'Recovery-*' | Where-Object { $priorRecovery -notcontains $_.Name })
    Check ($newRecovery.Count -eq 1) 'Expected one persistent recovery receipt after process exit'
    $recovery = $newRecovery[0].FullName
    $entries = @(Get-ChildItem -LiteralPath $recovery -Force)
    $expectedReceiptNames = @('registration-state.json', 'registration-0.bak', 'registration-1.bak', 'registration-2.bak')
    Check ($entries.Count -eq 4) 'Recovery contains unexpected files or profile copies'
    foreach ($entry in $entries) {
        Check (!$entry.PSIsContainer -and $expectedReceiptNames -contains $entry.Name -and !($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Unexpected recovery entry'
    }
    for ($i=0; $i -lt 3; $i++) {
        Check ((Get-FileHash -LiteralPath (Join-Path $recovery ("registration-$i.bak"))).Hash -eq $snapshotHashes[$i]) 'Recovery backup differs from original registration file'
    }
    $receipt = Get-Content -LiteralPath (Join-Path $recovery 'registration-state.json') -Raw | ConvertFrom-Json
    Check ($receipt.keyExists -and $receipt.files.Count -eq 3 -and @($receipt.files | Where-Object { !$_.exists }).Count -eq 0) 'Recovery JSON lost original file presence'
    $normalizedValues = @($receipt.values | Sort-Object name | ForEach-Object { [pscustomobject]@{name=$_.name;kind=$_.kind;value=$_.value} })
    Check ((ConvertTo-Json -InputObject $normalizedValues -Compress) -ceq $snapshotRegistry) 'Recovery JSON differs from typed registry snapshot'
    Profile-Intact
    Check (Test-Path -LiteralPath "$program.pending") 'Failed new program was not retained'
    # Keep the actual product recovery directory through recovery and uninstall.
    # Its continued presence must not make successful removal of owned files fail.
    $recoveryHashes = @{}
    foreach ($entry in $entries) { $recoveryHashes[$entry.Name] = (Get-FileHash -LiteralPath $entry.FullName).Hash }
    Remove-RejectedPending
    Run-Installer $Setup '/S' $true
    Payload-Intact; Registration-Intact
    Passed ('real external-uninstaller write lock: independent old-program rollback, unchanged external, persistent exact JSON/backups, recovery install')
    # Modified owned bytes must fail closed before uninstall changes any other payload.
    $target = Join-Path $program 'NotStoreConfigHere.txt'
    $original = [IO.File]::ReadAllBytes($target)
    [IO.File]::WriteAllText($target, 'SYNTHETIC MODIFIED FILE')
    Run-Installer $external '/S' $false
    Check ((Get-Content -LiteralPath $target -Raw) -eq 'SYNTHETIC MODIFIED FILE') 'Modified file deleted'
    Registration-Intact; Profile-Intact
    [IO.File]::WriteAllBytes($target, $original)
    Payload-Intact
    Passed ('modified owned payload rejects uninstall and preserves registration/profile')
    # Real Windows handle denial, not a mocked helper or product fault-injection flag.
    $lock = [IO.File]::Open($target, 'Open', 'Read', 'Read')
    try { Run-Installer $external '/S' $false }
    finally { $lock.Dispose() }
    Check (Test-Path -LiteralPath $target) 'Locked file disappeared'
    Check (Test-Path -LiteralPath $registry) 'Failed uninstall removed Apps entry'
    Check (Test-Path -LiteralPath "$program\ter-owned-files.json") 'Failed uninstall lost ownership metadata'
    Profile-Intact
    Passed ('locked owned payload rejects uninstall; Apps entry and ownership metadata retained')
    # Missing approved payload members are allowed on retry; finish after unlocking.
    Run-Installer $external '/S' $true
    Check (!(Test-Path -LiteralPath $registry)) 'Successful uninstall retained Apps entry'
    Check (!(Test-Path -LiteralPath $desktop) -and !(Test-Path -LiteralPath $menu)) 'Successful uninstall retained shortcuts'
    Profile-Intact
    Check (Test-Path -LiteralPath $recovery -PathType Container) 'Uninstall deleted persisted recovery evidence'
    $remainingReceipt = @(Get-ChildItem -LiteralPath $recovery -Force)
    Check ($remainingReceipt.Count -eq $recoveryHashes.Count) 'Uninstall changed recovery directory contents'
    foreach ($entry in $remainingReceipt) {
        Check (!$entry.PSIsContainer -and $recoveryHashes.ContainsKey($entry.Name)) 'Unexpected recovery content after uninstall'
        Check ((Get-FileHash -LiteralPath $entry.FullName).Hash -eq $recoveryHashes[$entry.Name]) 'Uninstall changed persisted recovery evidence'
    }
    Passed ('successful uninstall after unlocking preserves synthetic profile and exact persistent recovery JSON/backups')
    Write-Output 'Scope: silent lifecycle on hosted Windows Server 2022; UAC/SmartScreen/DPI/physical Windows 11 acceptance not assessed.'
    exit 0
} catch {
    Write-Error $_
    exit 1
}
