"""Exercise the actual cleanup guard with exited/live/unreadable process observations."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest


class ProcessIdentityTests(unittest.TestCase):
    def test_actual_stale_snapshot_observation_preserves_live_mismatch_refusal(self):
        shell = shutil.which('powershell.exe') or shutil.which('pwsh')
        if not shell:
            self.skipTest('PowerShell unavailable')
        source = pathlib.Path(__file__).with_name('check-windows-tun-path.ps1').read_text(encoding='utf-8-sig')
        functions = source[source.index('function Record-CoreSnapshotSkip'):source.index('function Http-Probe')]
        script = """
param([string]$NativeShell)
$ErrorActionPreference='Stop'
$script:result=[ordered]@{}
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message } }
FUNCTIONS
$proof=Test-StaleCoreSnapshotObservation $NativeShell
Check ($proof.original_lookup_failed -and $proof.exited_snapshot_skipped -and $proof.live_mismatch_rejected) 'Incomplete real process observation contract'
if ($env:OS -eq 'Windows_NT') { Check $proof.actual_windows_cim 'Native Windows must use actual CIM snapshot' }
# Only whitelisted categories/counts can cross the receipt boundary.
Record-CoreSnapshotSkip ([pscustomobject]@{CommandLine='owned secret-folder/configTestabcdef1234.json'})
Check ($script:result.core_snapshot_skips.speedtest -eq 1) 'Expected speedtest classification'
$json=ConvertTo-Json $script:result -Compress
Check ($json -notmatch 'secret-folder|abcdef|ProcessId|CommandLine|ExecutablePath') 'Raw snapshot identity escaped'
""".replace('FUNCTIONS', functions)
        with tempfile.TemporaryDirectory() as temp:
            target = pathlib.Path(temp) / 'stale-snapshot.ps1'
            target.write_text(script, encoding='utf-8-sig')
            result = subprocess.run([shell, '-NoLogo', '-NoProfile', '-File', str(target), shell], capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors='replace'))

    def test_actual_owned_native_exit_zero_nonzero_and_timeout(self):
        shell = shutil.which('powershell.exe') or shutil.which('pwsh')
        if not shell:
            self.skipTest('PowerShell unavailable')
        source = pathlib.Path(__file__).with_name('check-windows-tun-path.ps1').read_text(encoding='utf-8-sig')
        function = source[source.index('function Invoke-OwnedNativeCheck'):source.index('function Http-Probe')]
        script = """
param([string]$NativeShell)
$ErrorActionPreference='Stop'
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message } }
FUNCTION
$a=Invoke-OwnedNativeCheck $NativeShell '-NoLogo -NoProfile -NonInteractive -Command "exit 0"' 5000
$b=Invoke-OwnedNativeCheck $NativeShell '-NoLogo -NoProfile -NonInteractive -Command "exit 7"' 5000
$c=Invoke-OwnedNativeCheck $NativeShell '-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Seconds 10"' 100
Check (!$a.timed_out -and $a.exit -eq 0 -and $a.native_handle_owned) 'Exit0 not captured'
Check (!$b.timed_out -and $b.exit -eq 7 -and $b.native_handle_owned) 'Exit7 not captured'
Check ($c.timed_out -and $c.native_handle_owned) 'Timeout not captured'
""".replace('FUNCTION', function)
        with tempfile.TemporaryDirectory() as temp:
            target = pathlib.Path(temp) / 'native-exit.ps1'
            target.write_text(script, encoding='utf-8-sig')
            result = subprocess.run([shell, '-NoLogo', '-NoProfile', '-File', str(target), shell], capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors='replace'))

    def test_actual_owned_handle_exit_between_identity_and_kill(self):
        shell = shutil.which('powershell.exe') or shutil.which('pwsh')
        if not shell:
            self.skipTest('PowerShell unavailable')
        source = pathlib.Path(__file__).with_name('check-windows-tun-path.ps1').read_text(encoding='utf-8-sig')
        functions = source[source.index('function Assert-OwnedIdentity'):source.index('function Stop-Fixture')]
        script = """
param([string]$NativeShell)
$ErrorActionPreference='Stop'
$script:result=[ordered]@{cleanup_identity_observations=@()}
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message } }
FUNCTIONS
$p=[Diagnostics.Process]::new()
try {
    $p.StartInfo=[Diagnostics.ProcessStartInfo]::new($NativeShell,'-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Milliseconds 500"')
    $p.StartInfo.UseShellExecute=$false;$p.StartInfo.CreateNoWindow=$true
    Check ($p.Start()) 'Process start failed'
    $null=$p.Handle
    $record=@{path=$p.Path;ticks=$p.StartTime.ToUniversalTime().Ticks}
    Assert-OwnedIdentity $p $record
    Check ($p.WaitForExit(5000)) 'Natural exit missing'
    Stop-VerifiedHandle $p
} finally { if (!$p.HasExited) {$p.Kill();$null=$p.WaitForExit(5000)};$p.Dispose() }
""".replace('FUNCTIONS', functions)
        with tempfile.TemporaryDirectory() as temp:
            target = pathlib.Path(temp) / 'exit-race.ps1'
            target.write_text(script, encoding='utf-8-sig')
            result = subprocess.run([shell, '-NoLogo', '-NoProfile', '-File', str(target), shell], capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors='replace'))

    def test_observation_never_relaxes_cleanup_identity(self):
        shell = shutil.which('powershell.exe') or shutil.which('pwsh')
        if not shell:
            self.skipTest('PowerShell unavailable')
        source = pathlib.Path(__file__).with_name('check-windows-tun-path.ps1').read_text(encoding='utf-8-sig')
        start = source.index('            $identity=[ordered]@{')
        end = source.index("            Check ($sameIdentity) 'Owned core PID identity changed'", start) + len("            Check ($sameIdentity) 'Owned core PID identity changed'")
        guard = source[start:end]
        # Execute the product harness guard, not a second implementation of its decision.
        script = """
$ErrorActionPreference='Stop'
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message } }
function Observe($process,$expectedPass,$expectedExit,$unreadable=$false) {
    $script:result=[ordered]@{cleanup_identity_observations=@()}
    $record=@{path='synthetic-owned';ticks=[DateTime]::UnixEpoch.Ticks}
    $p=$process
    $passed=$false
    try {
GUARD
        $passed=$true
    } catch {}
    if ($passed -ne $expectedPass) {throw 'Guard acceptance changed'}
    if (!$expectedPass) {
        $observations=@($script:result.cleanup_identity_observations | Where-Object { $null -ne $_ })
        if ($observations.Count -ne 1 -or $observations[0].exited_after_read -ne $expectedExit) {throw 'Missing exit observation'}
        if ($unreadable -and $observations[0].properties_readable) {throw 'Unreadable properties reported readable'}
        $json=ConvertTo-Json $observations -Compress
        if ($json -match 'synthetic-owned|Ticks|1970') {throw 'Sensitive identity values retained'}
    }
}
Observe ([pscustomobject]@{Path='synthetic-owned';StartTime=[DateTime]::UnixEpoch;HasExited=$false}) $true $false
Observe ([pscustomobject]@{Path='other-process';StartTime=[DateTime]::UnixEpoch;HasExited=$false}) $false $false
Observe ([pscustomobject]@{Path=$null;StartTime=[DateTime]::UnixEpoch;HasExited=$true}) $false $true
Observe ([pscustomobject]@{Path='synthetic-owned';StartTime=[DateTime]::UnixEpoch.AddSeconds(1);HasExited=$false}) $false $false
$unreadable=[pscustomobject]@{Path='synthetic-owned';HasExited=$false}
$unreadable | Add-Member ScriptProperty StartTime { throw 'unreadable process property' }
Observe $unreadable $false $false $true
""".replace('GUARD', guard)
        # UnixEpoch is not present on Windows PowerShell5.1's .NET Framework.
        script = script.replace('[DateTime]::UnixEpoch', "([DateTime]::new(1970,1,1,0,0,0,[DateTimeKind]::Utc))")
        with tempfile.TemporaryDirectory() as temp:
            target = pathlib.Path(temp) / 'identity.ps1'
            target.write_text(script, encoding='utf-8-sig')
            result = subprocess.run([shell, '-NoLogo', '-NoProfile', '-File', str(target)], capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr.decode(errors='replace'))


if __name__ == '__main__':
    unittest.main()
