"""Exercise the actual cleanup guard with exited/live/unreadable process observations."""
import pathlib
import shutil
import subprocess
import tempfile
import unittest


class ProcessIdentityTests(unittest.TestCase):
    def test_observation_never_relaxes_cleanup_identity(self):
        shell = shutil.which('powershell.exe') or shutil.which('pwsh')
        if not shell:
            self.skipTest('PowerShell unavailable')
        source = pathlib.Path(__file__).with_name('check-windows-tun-path.ps1').read_text(encoding='utf-8-sig')
        start = source.index('            $identity=[ordered]@{')
        end = source.index('            Stop-Process -Id $p.Id -Force', start)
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
