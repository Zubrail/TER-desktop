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
    $root = Join-Path $env:LOCALAPPDATA 'Programs\TER.previous'
    Assert-NoReparseAncestors $root
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'Programs\TER')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'Programs\TER.pending')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'TER-Installer')
    Assert-NoReparseAncestors (Join-Path $env:LOCALAPPDATA 'TER-Installer\Uninstall.exe')
    if ($env:TER_INSTALLER_VALIDATE_ONLY -eq '1') {
        $current = Join-Path $env:LOCALAPPDATA 'Programs\TER'
        if (Test-Path -LiteralPath $current) {
            $queue = New-Object 'System.Collections.Generic.Queue[string]'
            $queue.Enqueue($current)
            while ($queue.Count) {
                foreach ($item in @(Get-ChildItem -LiteralPath $queue.Dequeue() -Force)) {
                    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point retained: $($item.FullName)" }
                    if ($item.PSIsContainer) { $queue.Enqueue($item.FullName) }
                }
            }
        }
        exit 0
    }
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
    # Missing owned files are harmless. Never recursively delete a directory.
    foreach ($item in $items) { if (!$item.PSIsContainer) { Remove-Item -LiteralPath $item.FullName -Force } }
    foreach ($item in ($items | Where-Object PSIsContainer | Sort-Object { $_.FullName.Length } -Descending)) {
        [IO.Directory]::Delete($item.FullName, $false)
    }
    [IO.Directory]::Delete($root, $false)
    exit 0
} catch { Write-Output $_.Exception.Message; exit 1 }
