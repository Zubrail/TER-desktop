# Invoked by per-user NSIS only. All checks precede any deletion.
$ErrorActionPreference = 'Stop'
try {
    if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
        # Windows PowerShell5.1 otherwise passes bare System.dll to csc. NSIS
        # runs here from $PLUGINSDIR, which contains its native System.dll.
        # Resolve references from already-loaded BCL types, never from cwd.
        try {
            $references = @(
                [object].Assembly.Location
                [System.Diagnostics.Process].Assembly.Location
                [System.Linq.Enumerable].Assembly.Location
                [System.Security.Principal.WindowsIdentity].Assembly.Location
            ) | Select-Object -Unique
            Add-Type -ReferencedAssemblies $references -ErrorAction Stop -TypeDefinition @'
@LEGACY_PROCESS_SOURCE@
'@
        } catch { throw 'TER_PREFLIGHT_COMPILER_FAILED' }
        $blocking = [TerInstall.ProcessIdentity]::BlockingCurrentUserProcess()
        if ($blocking) { throw "Close the running TER application first: $blocking" }
    }
    function Assert-NoReparseAncestors([string]$path) {
        $cursor = [IO.Path]::GetFullPath($path)
        while ($cursor) {
            if (Test-Path -LiteralPath $cursor) {
                $item = Get-Item -LiteralPath $cursor -Force
                if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse ancestor retained: $cursor" }
            }
            $parent = [IO.Path]::GetDirectoryName($cursor)
            if ($parent -eq $cursor) { break }
            $cursor = $parent
        }
    }
    # Registration rollback uses only the existing private installer directory.
    $stateMode = $env:TER_INSTALLER_STATE_MODE
    if ($stateMode) {
        $stateRoot = $env:TER_INSTALLER_STATE_ROOT
        if ($stateMode -eq 'retain') {
            $destination = ''
            try {
                Assert-NoReparseAncestors $stateRoot
                $parent = Join-Path $env:LOCALAPPDATA 'TER-Installer'
                Assert-NoReparseAncestors $parent
                [IO.Directory]::CreateDirectory($parent) | Out-Null
                $destination = Join-Path $parent ('Recovery-' + [Guid]::NewGuid().ToString('N'))
                if (Test-Path -LiteralPath $destination) { throw 'Recovery destination already exists' }
                [IO.Directory]::CreateDirectory($destination) | Out-Null
                Assert-NoReparseAncestors $destination
                $required = Join-Path $stateRoot 'registration-state.json'
                if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw 'Registration snapshot missing' }
                # Preserve uninstall retry metadata only if its exact manifest is compiled-approved.
                $receiptNames = @('registration-state.json','registration-0.bak','registration-1.bak','registration-2.bak')
                $ownership = Join-Path $stateRoot 'ter-owned-files.json'
                if (Test-Path -LiteralPath $ownership) {
                    Assert-NoReparseAncestors $ownership
                    $approvedReceiptManifests = @(@APPROVED_HASHES@)
                    $ownershipHash = (Get-FileHash -LiteralPath $ownership -Algorithm SHA256).Hash.ToLowerInvariant()
                    if ($approvedReceiptManifests -notcontains $ownershipHash) { throw 'Unapproved recovery ownership manifest retained privately' }
                    $receiptNames += 'ter-owned-files.json'
                }
                # Exact private snapshot files only; no profile, scan, or recursive copy.
                foreach ($name in $receiptNames) {
                    $source = Join-Path $stateRoot $name
                    if (!(Test-Path -LiteralPath $source)) { continue }
                    Assert-NoReparseAncestors $source
                    $target = Join-Path $destination $name
                    $input = [IO.File]::Open($source,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
                    try {
                        # CreateNew never overwrites an existing file, even on a collision.
                        $output = [IO.File]::Open($target,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
                        try { $input.CopyTo($output) } finally { $output.Dispose() }
                    } finally { $input.Dispose() }
                    if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw 'Recovery copy hash mismatch' }
                }
                Write-Output ('TER-RECOVERY-SAVED: ' + $destination)
                exit 0
            } catch {
                Write-Output ('TER-RECOVERY-SAVE-FAILED: ' + $destination)
                exit 1
            }
        }
        Assert-NoReparseAncestors $stateRoot
        if (!(Test-Path -LiteralPath $stateRoot -PathType Container)) { throw 'Registration state directory missing' }
        $stateFile = Join-Path $stateRoot 'registration-state.json'
        $program = Join-Path $env:LOCALAPPDATA 'Programs\TER'
        $paths = @(
            (Join-Path $env:LOCALAPPDATA 'TER-Installer\Uninstall.exe'),
            (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'TER.lnk'),
            (Join-Path ([Environment]::GetFolderPath('Programs')) 'TER\TER.lnk')
        )
        foreach ($path in $paths) { Assert-NoReparseAncestors $path }
        $registryPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\TER'
        $names = @('DisplayName','DisplayVersion','Publisher','InstallLocation','DisplayIcon','UninstallString','NoModify','NoRepair')
        if ($stateMode -eq 'snapshot') {
            $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($registryPath)
            $values = @()
            try {
                foreach ($name in $names) {
                    $exists = $key -and $key.GetValueNames() -contains $name
                    if ($exists) {
                        $values += @{name=$name;kind=[string]$key.GetValueKind($name);value=$key.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)}
                    }
                }
                $files = @()
                for ($i=0; $i -lt $paths.Count; $i++) {
                    $exists = Test-Path -LiteralPath $paths[$i]
                    if ($exists) {
                        if (!(Test-Path -LiteralPath $paths[$i] -PathType Leaf)) { throw 'Registration file path is not a file' }
                        Copy-Item -LiteralPath $paths[$i] -Destination (Join-Path $stateRoot ('registration-' + $i + '.bak'))
                    }
                    $files += @{exists=[bool]$exists}
                }
                @{keyExists=[bool]$key;values=$values;files=$files} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $stateFile -Encoding UTF8
            } finally { if ($key) { $key.Dispose() } }
            exit 0
        }
        if ($stateMode -eq 'restore') {
            $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
            if ($state.files.Count -ne 3) { throw 'Invalid registration state' }
            $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($registryPath)
            try {
                foreach ($name in $names) {
                    $saved = @($state.values | Where-Object name -eq $name)
                    if (!$saved.Count) { $key.DeleteValue($name,$false); continue }
                    $entry = $saved[0]
                    $kind = [Microsoft.Win32.RegistryValueKind][Enum]::Parse([Microsoft.Win32.RegistryValueKind],[string]$entry.kind)
                    $value = $entry.value
                    switch ($kind) {
                        DWord { $value = [int]$value }
                        QWord { $value = [long]$value }
                        Binary { $value = [byte[]]$value }
                        None { $value = [byte[]]$value }
                        MultiString { $value = [string[]]$value }
                        default { $value = [string]$value }
                    }
                    $key.SetValue($name,$value,$kind)
                }
                $removeEmptyKey = !$state.keyExists -and !$key.ValueCount -and !$key.SubKeyCount
            } finally { $key.Dispose() }
            if ($removeEmptyKey) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($registryPath,$false) }
            for ($i=0; $i -lt $paths.Count; $i++) {
                if ($state.files[$i].exists) {
                    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($paths[$i])) | Out-Null
                    Copy-Item -LiteralPath (Join-Path $stateRoot ('registration-' + $i + '.bak')) -Destination $paths[$i] -Force
                } elseif (Test-Path -LiteralPath $paths[$i]) {
                    # Remove only this attempt's exact generated artifacts, never an unknown file.
                    if ($i -eq 0) {
                        $expected = Join-Path $stateRoot 'Uninstall.exe'
                        if (!(Test-Path -LiteralPath $expected) -or (Get-FileHash -LiteralPath $expected).Hash -ne (Get-FileHash -LiteralPath $paths[$i]).Hash) { throw 'Unknown uninstaller retained' }
                    } else {
                        $shell = New-Object -ComObject WScript.Shell
                        $shortcut = $shell.CreateShortcut($paths[$i])
                        if ($shortcut.TargetPath -ne (Join-Path $program 'TER.exe') -or $shortcut.WorkingDirectory -ne $program) { throw 'Unknown shortcut retained' }
                    }
                    Remove-Item -LiteralPath $paths[$i] -Force
                }
            }
            exit 0
        }
        throw 'Unknown registration state operation'
    }
    $root = Join-Path $env:LOCALAPPDATA 'Programs\TER.previous'
    Assert-NoReparseAncestors $root
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'Programs\TER')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'Programs\TER.pending')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'TER-Installer')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'TER-Installer\Uninstall.exe')
    $validateOnly = $env:TER_INSTALLER_VALIDATE_ONLY -eq '1'
    if ($validateOnly) { $root = Join-Path $env:LOCALAPPDATA 'Programs\TER' }
    if (!(Test-Path -LiteralPath $root)) { exit 0 }
    $items = @()
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($root)
    while ($queue.Count) {
        $directory = $queue.Dequeue()
        foreach ($item in @(Get-ChildItem -LiteralPath $directory -Force)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point retained: $($item.FullName)" }
            $items += $item
            if ($item.PSIsContainer) { $queue.Enqueue($item.FullName) }
        }
    }
    $manifestPath = Join-Path $root 'ter-owned-files.json'
    $allowed = @(@APPROVED_HASHES@)
    $manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($allowed -notcontains $manifestHash) { throw "Unrecognized ownership manifest: $manifestPath" }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $known = @{}
    $knownDirectories = @{}
    foreach ($entry in $manifest.files) {
        $relative = [string]$entry.path
        if ($relative -match '(^[\\/]|:|\$|(^|[\\/])\.\.([\\/]|$))') { throw "Invalid ownership path: $relative" }
        $relative = $relative.Replace('/', '\')
        $known[$relative] = [string]$entry.sha256
        $parent = [IO.Path]::GetDirectoryName($relative)
        while ($parent) { $knownDirectories[$parent] = $true; $parent = [IO.Path]::GetDirectoryName($parent) }
    }
    foreach ($item in $items) {
        $relative = $item.FullName.Substring($root.Length + 1)
        if ($item.PSIsContainer) {
            if (!$knownDirectories.ContainsKey($relative)) { throw "Unknown directory retained: $($item.FullName)" }
            continue
        }
        if ($relative -eq 'ter-owned-files.json') { continue }
        if (!$known.ContainsKey($relative)) { throw "Unknown file retained: $($item.FullName)" }
        $actual = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $known[$relative]) { throw "Modified file retained: $($item.FullName)" }
    }
    if ($validateOnly) { exit 0 }
    # Missing owned files are harmless. Never recursively delete a directory.
    foreach ($item in $items) { if (!$item.PSIsContainer) { Remove-Item -LiteralPath $item.FullName -Force } }
    foreach ($item in ($items | Where-Object PSIsContainer | Sort-Object { $_.FullName.Length } -Descending)) {
        [IO.Directory]::Delete($item.FullName, $false)
    }
    [IO.Directory]::Delete($root, $false)
    exit 0
} catch { Write-Output $_.Exception.Message; exit 1 }
