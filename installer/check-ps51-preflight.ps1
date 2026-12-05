# Native Windows PowerShell5.1 regression only. Never run cleanup or change profiles.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1 -or $PSVersionTable.PSEdition -ne 'Desktop') {
    Write-Output 'FAIL: use Windows PowerShell5.1 Desktop'; exit 2
}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('TER-preflight-check-' + [Guid]::NewGuid().ToString('N'))
try {
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    Copy-Item -LiteralPath (Join-Path $env:TER_PREFLIGHT_TEST_ROOT 'System.dll') -Destination (Join-Path $fixture 'System.dll')
    $full = [IO.File]::ReadAllText((Join-Path $env:TER_PREFLIGHT_TEST_ROOT 'cleanup-previous.ps1'))
    $source = [regex]::Match($full, "@'\r?\n([\s\S]*?)\r?\n'@").Groups[1].Value
    if (!$source -or $full.IndexOf('        $blocking =') -lt 0) { throw 'invalid fixture' }
    $fixed = $full.Substring(0, $full.IndexOf('        $blocking =')) + "`n    }`n} catch { throw }`n"
    [IO.File]::WriteAllText((Join-Path $fixture 'source.cs'), $source)
    [IO.File]::WriteAllText((Join-Path $fixture 'fixed.ps1'), $fixed)
    $quoted = $fixture.Replace("'", "''")
    $prefix = "[Environment]::CurrentDirectory='$quoted'; Set-Location -LiteralPath '$quoted'; "
    $badCode = $prefix + "try { Add-Type -TypeDefinition ([IO.File]::ReadAllText('$quoted\source.cs')) -ErrorAction Stop; exit 9 } catch { if (`$_.ToString() -match 'CS0009|metadata|метадан') { exit 0 }; exit 8 }"
    $bad = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($badCode))
    $discard = & (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -EncodedCommand $bad 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'negative shadow fixture did not reproduce' }
    $goodCode = $prefix + "try { & ([scriptblock]::Create([IO.File]::ReadAllText('$quoted\fixed.ps1'))); if (!('TerInstall.ProcessIdentity' -as [type])) { exit 7 }; exit 0 } catch { exit 6 }"
    $good = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($goodCode))
    $discard = & (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -EncodedCommand $good 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'fixed native compiler fixture failed' }
    Write-Output 'PASS: native Windows PowerShell5.1 old shadow fails; exact fixed preflight compiler succeeds'
    exit 0
} catch { Write-Output 'FAIL: TER native compiler regression'; exit 1 }
finally {
    # Delete only the three exact files this test created, never recurse.
    foreach ($name in @('System.dll', 'source.cs', 'fixed.ps1')) {
        $file = Join-Path $fixture $name
        if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture, $false) }
}
