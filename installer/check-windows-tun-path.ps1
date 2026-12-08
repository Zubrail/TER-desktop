# Disposable hosted-runner causal check; normal Release app, no product test hooks/account/remote credentials.
param([Parameter(Mandatory=$true)][string]$OldZip,
      [Parameter(Mandatory=$true)][string]$PayloadZip)
$ErrorActionPreference = 'Stop'
function Check([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
Check ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_OS -eq 'Windows') 'Requires disposable hosted Windows runner'
Check (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'Requires runner administrator; does not test UAC'
$fixtureProfile = Join-Path $env:LOCALAPPDATA 'TeRMiTuS'
$protected = Join-Path $env:ProgramData 'TeRMiTuS\core'
$work = Join-Path $protected 'work'
$helper = Join-Path $PSScriptRoot 'check-windows-old-profile.py'
$stage = Join-Path $env:RUNNER_TEMP 'ter-tun-causal'
$result = [ordered]@{scope='owned synthetic custom SOCKS freedom -> actual protected Xray public egress; not GUI Connect/Disconnect';phases=@();cleanup_identity_observations=@();ordinary_disconnect='NOT_TESTED'}
$app = $null
$owned = @()
$adapterIds = @()
$ownsFixtureScope = $false
$fixtureServer=$null
$publicIp = $null
$proxyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$proxyBefore = Get-ItemProperty $proxyPath | Select-Object ProxyEnable,ProxyServer,ProxyOverride,AutoConfigURL
$dnsBefore = @(Get-DnsClientServerAddress | Where-Object ServerAddresses | ForEach-Object {"$($_.InterfaceIndex)|$($_.AddressFamily)|$($_.ServerAddresses -join ',')"} | Sort-Object)
$md5 = [Security.Cryptography.MD5]::Create()
try { $deviceGuid = [Guid]::new($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes('wintunsingbox_tun'))) } finally { $md5.Dispose() }
$deviceId = "SWD\Wintun\{$deviceGuid}"

function Invoke-OwnedNativeCheck([string]$fileName,[string]$arguments,[int]$timeoutMs=5000) {
    $process=[Diagnostics.Process]::new()
    $started=$false
    try {
        $process.StartInfo=[Diagnostics.ProcessStartInfo]::new($fileName,$arguments)
        $process.StartInfo.UseShellExecute=$false
        $process.StartInfo.CreateNoWindow=$true
        $process.StartInfo.RedirectStandardOutput=$true
        $process.StartInfo.RedirectStandardError=$true
        $started=$process.Start()
        Check ($started) 'Owned native validation did not start'
        # Process.Start retains its native handle, unlike Windows PowerShell5.1 Start-Process redirects.
        Check ($process.Handle -ne [IntPtr]::Zero) 'Owned native validation handle unavailable'
        $stdoutDrain=$process.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
        $stderrDrain=$process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        $finished=$process.WaitForExit($timeoutMs)
        if (!$finished) { $process.Kill();Check ($process.WaitForExit(5000)) 'Owned native validation timeout cleanup failed' }
        Check ($null -ne $process.ExitCode) 'Owned native validation exit code unavailable'
        Check ($stdoutDrain.Wait(2000) -and $stderrDrain.Wait(2000)) 'Owned native validation output drain did not finish'
        return [pscustomobject]@{exit=[int]$process.ExitCode;timed_out=(!$finished);native_handle_owned=$true}
    } finally {
        if ($started -and !$process.HasExited) { $process.Kill();$null=$process.WaitForExit(5000) }
        $process.Dispose()
    }
}
function Record-CoreSnapshotSkip($snapshot) {
    # Only fixed categories, never process IDs, command lines or generated config names.
    $kind=if ([string]$snapshot.CommandLine -match '(?i)configTest[0-9a-f]+[.]json') {'speedtest'} elseif ([string]$snapshot.CommandLine -match '(?i)configPre[.]json') {'tun'} elseif ([string]$snapshot.CommandLine -match '(?i)config[.]json') {'main'} else {'other'}
    if (!$script:result.core_snapshot_skips) { $script:result.core_snapshot_skips=[ordered]@{total=0;speedtest=0;tun=0;main=0;other=0} }
    $script:result.core_snapshot_skips.total++
    $script:result.core_snapshot_skips[$kind]++
}
function Read-LiveCoreRecord($snapshot) {
    $process=$null
    try {
        try { $process=[Diagnostics.Process]::GetProcessById([int]$snapshot.ProcessId) }
        catch [ArgumentException] { Record-CoreSnapshotSkip $snapshot;return $null }
        # Acquire this native handle before reading identity, without a second PID lookup.
        try {
            $null=$process.Handle
            if ($process.HasExited) { Record-CoreSnapshotSkip $snapshot;return $null }
            $path=$process.Path;$ticks=$process.StartTime.ToUniversalTime().Ticks
        } catch {
            if ($process.HasExited) { Record-CoreSnapshotSkip $snapshot;return $null }
            throw
        }
        if ($process.HasExited) { Record-CoreSnapshotSkip $snapshot;return $null }
        Check (![string]::IsNullOrWhiteSpace($path) -and $path -ceq [string]$snapshot.ExecutablePath) 'Live core snapshot identity changed or unreadable'
        return [pscustomobject]@{pid=$process.Id;path=$path;ticks=$ticks}
    } finally { if ($process) { $process.Dispose() } }
}
function Get-LiveAppCoreSnapshots {
    foreach ($snapshot in @(Get-CimInstance Win32_Process | Where-Object { $_.ParentProcessId -eq $script:app.Id -and $_.ExecutablePath -in @((Join-Path $script:protected 'xray.exe'),(Join-Path $script:protected 'sing-box.exe')) })) {
        $record=Read-LiveCoreRecord $snapshot
        if ($null -ne $record) {
            # Keep the existing command-line/config assertions and count only observed live cores.
            [pscustomobject]@{ProcessId=$record.pid;ExecutablePath=$record.path;CommandLine=$snapshot.CommandLine;TerOwnedRecord=$record}
        }
    }
}
function Test-StaleCoreSnapshotObservation([string]$nativeShell) {
    $process=[Diagnostics.Process]::new()
    try {
        $arguments='-NoLogo -NoProfile -NonInteractive -Command "[Console]::WriteLine(''TER-STALE-READY'');[Console]::Out.Flush();[Console]::ReadLine() | Out-Null"'
        $process.StartInfo=[Diagnostics.ProcessStartInfo]::new($nativeShell,$arguments)
        $process.StartInfo.UseShellExecute=$false;$process.StartInfo.CreateNoWindow=$true
        $process.StartInfo.RedirectStandardInput=$true;$process.StartInfo.RedirectStandardOutput=$true
        Check ($process.Start()) 'Owned stale-snapshot process did not start'
        $null=$process.Handle
        $ready=$process.StandardOutput.ReadLineAsync()
        Check ($ready.Wait(5000) -and $ready.Result -ceq 'TER-STALE-READY') 'Owned stale-snapshot readiness failed'
        Check (!$process.HasExited) 'Owned stale-snapshot process exited before live proof'
        if ($env:OS -eq 'Windows_NT') {
            $snapshots=@(Get-CimInstance Win32_Process -Filter ('ProcessId='+$process.Id))
            Check ($snapshots.Count -eq 1) 'Owned native CIM snapshot unavailable'
            $snapshot=$snapshots[0]
        } else {
            # Host PowerShell checks only; hosted Windows must execute the real CIM branch.
            $snapshot=[pscustomobject]@{ProcessId=$process.Id;ExecutablePath=$process.Path;CommandLine='owned synthetic exit'}
        }
        Check ($null -ne (Read-LiveCoreRecord $snapshot)) 'Live owned snapshot was skipped'
        $wrong=[pscustomobject]@{ProcessId=$process.Id;ExecutablePath='wrong-owned-image';CommandLine='owned synthetic exit'}
        $refused=$false;try { $null=Read-LiveCoreRecord $wrong } catch { $refused=$true }
        Check $refused 'Live mismatched snapshot must fail closed'
        $process.StandardInput.WriteLine('owned-release');$process.StandardInput.Flush();$process.StandardInput.Close()
        Check ($process.WaitForExit(5000)) 'Owned stale-snapshot process did not naturally exit'
        Check ($process.ExitCode -eq 0) 'Owned stale-snapshot child failed'
        $oldFailed=$false;try { $null=Get-Process -Id $snapshot.ProcessId -ErrorAction Stop } catch { $oldFailed=$_.FullyQualifiedErrorId -like 'NoProcessFoundForGivenId*' }
        Check $oldFailed 'Original stale PID lookup did not reproduce'
        $before=[int]$script:result.core_snapshot_skips.total
        Check ($null -eq (Read-LiveCoreRecord $snapshot)) 'Exited snapshot was accepted as a live core'
        Check ([int]$script:result.core_snapshot_skips.total -eq ($before+1)) 'Missing bounded stale observation count'
        return [ordered]@{original_lookup_failed=$true;exited_snapshot_skipped=$true;live_mismatch_rejected=$true;actual_windows_cim=($env:OS -eq 'Windows_NT');stdout_ready=$true;natural_exit_after_live_proof=$true}
    } finally { if (!$process.HasExited) { $process.Kill();$null=$process.WaitForExit(5000) };$process.Dispose() }
}
function Http-Probe {
    $curlArgs=@('--noproxy','*','--silent','--connect-timeout','3','--max-time','6','--output','NUL','--write-out','%{http_code}|%{ssl_verify_result}')
    if ($script:publicIp) { $curlArgs+=@('--resolve',('www.gstatic.com:443:'+$script:publicIp)) }
    $values = & curl.exe @curlArgs 'https://www.gstatic.com/generate_204'
    return [pscustomobject]@{exit=$LASTEXITCODE;result=($values -join '')}
}
function Head-Probe([string]$target,[int]$socksPort=0) {
    Check ($target -in @('google','gstatic')) 'Unknown fixed health-control target'
    $errorFile=Join-Path $script:stage ('head-'+[Guid]::NewGuid().ToString('N')+'.stderr')
    $curlArgs=@('--silent','--show-error','--stderr',$errorFile,'--head','--connect-timeout','3','--max-time','6','--output','NUL','--write-out','%{http_code}|%{ssl_verify_result}')
    if ($socksPort -gt 0) {
        Check ($socksPort -le 65535) 'Invalid owned SOCKS port'
        $curlArgs+=@('--socks5-hostname',('127.0.0.1:'+$socksPort),'--noproxy','localhost,127.0.0.1')
    } else { $curlArgs+=@('--noproxy','*') }
    $values=& curl.exe @curlArgs ('https://www.'+$target+'.com/generate_204')
    $exit=$LASTEXITCODE
    $errorText=''
    if (Test-Path -LiteralPath $errorFile) {
        $reader=[IO.StreamReader]::new($errorFile)
        try { $chars=[char[]]::new(4096);$count=$reader.Read($chars,0,4096);$errorText=[string]::new($chars,0,$count) } finally { $reader.Dispose();Remove-Item -LiteralPath $errorFile }
    }
    $category=if ($exit -eq 0) {'none'} elseif ($errorText -match 'authentication') {'socks_auth_failed'} elseif ($errorText -match 'SOCKS5.*connection|SOCKS5.*connect') {'socks_reply_failed'} elseif ($errorText -match 'proxy.*closed|proxy.*close') {'proxy_closed'} elseif ($errorText -match 'Could not resolve') {'dns_resolution'} elseif ($errorText -match 'Failed to connect') {'tcp_connect_failed'} elseif ($exit -eq 28) {'timeout'} elseif ($errorText -match 'certificate') {'tls_certificate'} else {'other'}
    $reply=$null
    if ($category -eq 'socks_reply_failed' -and $errorText -match '\(([0-8])\)') { $reply=[int]$Matches[1] }
    return [pscustomobject]@{exit=$exit;result=($values -join '');category=$category;socks_reply_code=$reply}
}
function Head-Ok($probe) { return $probe.exit -eq 0 -and $probe.result -match '^2[0-9][0-9]\|0$' }
function Dns-Probe([string]$server='') {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $job = Start-Job -ArgumentList $server -ScriptBlock {
        param($server)
        try {
            $dnsArgs = @{Name='www.wikipedia.org';DnsOnly=$true;NoHostsFile=$true;ErrorAction='Stop'}
            if ($server) { $dnsArgs.Server=$server }
            $rows = Resolve-DnsName @dnsArgs
            $count=@($rows | Where-Object IPAddress).Count
            return @{ok=($count -gt 0);category=if ($count) {'answered'} else {'no_address_answer'};answer_count=$count}
        } catch { return @{ok=$false;category=[string]$_.CategoryInfo.Category;exception_type=$_.Exception.GetType().FullName} }
    }
    try {
        if (!(Wait-Job $job -Timeout 7)) { return [pscustomobject]@{ok=$false;category='job_timeout';elapsed_ms=$clock.ElapsedMilliseconds} }
        $answer=@(Receive-Job $job)[-1]
        if (!$answer) { return [pscustomobject]@{ok=$false;category='empty_job_result';elapsed_ms=$clock.ElapsedMilliseconds} }
        $answer.elapsed_ms=$clock.ElapsedMilliseconds
        return [pscustomobject]$answer
    } finally { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force }
}
function Assert-OwnedIdentity($p,$record) {
            $identity=[ordered]@{path_equal=$null;start_equal=$null;start_read_attempted=$false;properties_readable=$false;exited_after_read=$null;exit_readable=$false}
            try {
                $identity.path_equal=($p.Path -eq $record.path)
                # Preserve the original short circuit: do not read StartTime if Path differs.
                if ($identity.path_equal) {
                    $identity.start_read_attempted=$true
                    $identity.start_equal=($p.StartTime.ToUniversalTime().Ticks -eq $record.ticks)
                }
                $identity.properties_readable=$true
            } catch {
                try { $identity.exited_after_read=$p.HasExited;$identity.exit_readable=$true } catch {}
                $script:result.cleanup_identity_observations=@($script:result.cleanup_identity_observations)+@($identity)
                throw
            }
            $sameIdentity=$identity.path_equal -and $identity.start_equal
            if (!$sameIdentity) {
                try { $identity.exited_after_read=$p.HasExited;$identity.exit_readable=$true } catch {}
                $script:result.cleanup_identity_observations=@($script:result.cleanup_identity_observations)+@($identity)
            }
            Check ($sameIdentity) 'Owned core PID identity changed'
}
function Stop-VerifiedHandle([Diagnostics.Process]$process) {
    try { $process.Kill() } catch { if (!$process.HasExited) { throw } }
    Check ($process.WaitForExit(10000)) 'Owned core did not exit'
}
function Owned-Record($process) {
    try {
        $null=$process.Handle
        Check ($process.Path -in @((Join-Path $protected 'xray.exe'),(Join-Path $protected 'sing-box.exe'))) 'Unexpected Auto core image'
        return [pscustomobject]@{pid=$process.Id;path=$process.Path;ticks=$process.StartTime.ToUniversalTime().Ticks}
    } finally { $process.Dispose() }
}
function Test-OwnedExitRaceProof([string]$nativeShell) {
    $process=[Diagnostics.Process]::new()
    try {
        $arguments='-NoLogo -NoProfile -NonInteractive -Command "[Console]::WriteLine(''TER-OWNED-READY'');[Console]::Out.Flush();[Console]::ReadLine() | Out-Null"'
        $process.StartInfo=[Diagnostics.ProcessStartInfo]::new($nativeShell,$arguments)
        $process.StartInfo.UseShellExecute=$false;$process.StartInfo.CreateNoWindow=$true
        $process.StartInfo.RedirectStandardInput=$true;$process.StartInfo.RedirectStandardOutput=$true
        Check ($process.Start()) 'Owned exit-race process did not start'
        $null=$process.Handle
        $ready=$process.StandardOutput.ReadLineAsync()
        Check ($ready.Wait(5000) -and $ready.Result -ceq 'TER-OWNED-READY') 'Owned exit-race readiness failed'
        Check (!$process.HasExited) 'Owned exit-race process exited before identity proof'
        $record=@{path=$process.Path;ticks=$process.StartTime.ToUniversalTime().Ticks}
        Check (![string]::IsNullOrWhiteSpace($record.path)) 'Owned exit-race process identity unavailable'
        Assert-OwnedIdentity $process $record
        # Release only this owned child's stdin wait AFTER the same live identity proof.
        $process.StandardInput.WriteLine('owned-release');$process.StandardInput.Flush();$process.StandardInput.Close()
        Check ($process.WaitForExit(5000)) 'Owned exit-race process did not naturally exit'
        Check ($process.ExitCode -eq 0) 'Owned exit-race child failed'
        Stop-VerifiedHandle $process
        return [ordered]@{stdout_ready=$true;identity_proved_while_blocked=$true;natural_exit_after_release=$true;owned_handle_stop_after_exit=$true}
    } finally { if (!$process.HasExited) { $process.Kill();$null=$process.WaitForExit(5000) };$process.Dispose() }
}
function Stop-Fixture {
    if (!$script:ownsFixtureScope) { return }
    $pinned=[Collections.Generic.List[Diagnostics.Process]]::new()
    try {
        # Prove identity while live, before taskkill /T terminates descendants.
        foreach ($record in $script:owned) {
            $p=Get-Process -Id $record.pid -ErrorAction SilentlyContinue
            if ($p) {
                $pinned.Add($p)
                $handle=$p.Handle # Pin this native process before identity reads; no later PID lookup.
                Check ($null -ne $handle -and $handle -ne [IntPtr]::Zero) 'Owned core handle unavailable'
                Assert-OwnedIdentity $p $record
            }
        }
        if ($script:app) {
            $script:app.Refresh()
            if (!$script:app.HasExited) { & taskkill.exe /PID $script:app.Id /T /F | Out-Null; $null=$script:app.WaitForExit(10000) }
        }
        foreach ($process in $pinned) { Stop-VerifiedHandle $process }
    } finally { foreach ($process in $pinned) { $process.Dispose() } }
    # Same exact Wintun device removal used by WindowsUtils.RemoveTunDevice.
    # Baseline explicitly forbids this device before the fixture creates it.
    if (Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue) {
        & "$env:SystemRoot\System32\pnputil.exe" /remove-device $deviceId | Out-Null
        Check ($LASTEXITCODE -eq 0) 'Own fixture Wintun device cleanup failed'
    }
    $until=[DateTime]::UtcNow.AddSeconds(6)
    while ((Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue) -and [DateTime]::UtcNow -lt $until) { Start-Sleep -Milliseconds 250 }
    Check (!(Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue)) 'Own TUN adapter remains'
    foreach ($id in $script:adapterIds) { Check (!(Get-NetRoute -InterfaceIndex $id -ErrorAction SilentlyContinue)) 'Own TUN routes remain' }
    $script:app=$null; $script:owned=@(); $script:adapterIds=@()
}
function Start-App([string]$exe) {
    $script:app = Start-Process -FilePath $exe -WorkingDirectory ([IO.Path]::GetDirectoryName($exe)) -PassThru
}
function Read-DirectPaths($node) {
    $found=@()
    if ($node.outbound -eq 'direct') { $found += @($node.process_path) }
    foreach ($child in @($node.rules)) { if ($null -ne $child) { $found += Read-DirectPaths $child } }
    return $found
}
function Use-ConnectionButton([string]$expected='Connected', [bool]$invoke=$true) {
    $app.Refresh()
    if ($app.MainWindowHandle -eq [IntPtr]::Zero) { return [pscustomobject]@{state='manual_pending';reason='no_main_window'} }
    $job=Start-Job -ArgumentList $app.MainWindowHandle.ToInt64(),$app.Id,$expected,$invoke -ScriptBlock {
        param($handle,$pidExpected,$expected,$invoke)
        $didInvoke=$false
        try {
            Add-Type -AssemblyName UIAutomationClient
            Add-Type -AssemblyName UIAutomationTypes
            $window=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]::new($handle))
            if ($window.Current.ProcessId -ne $pidExpected) { return @{state='manual_pending';reason='window_identity_changed'} }
            $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)
            $buttons=$window.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition)
            $connectButtons=@($buttons | Where-Object { $_.Current.Name -in @('Turn protection on or off','Включить или выключить защиту') })
            $observed=@($connectButtons | ForEach-Object {
                $help=$_.Current.HelpText
                @{name=$_.Current.Name;help_state=if ($help -in @('Connected','Подключено','Disconnected','Отключено','Connecting','Подключение','Disconnecting','Отключение','Needs attention','Нужно внимание','Subscription expired','Подписка истекла','No connection to the TER server','Нет связи с сервером TER')) {$help} else {'other'};enabled=$_.Current.IsEnabled;offscreen=$_.Current.IsOffscreen}
            })
            $expectedStates=if ($expected -eq 'Connected') {@('Connected','Подключено')} else {@('Disconnected','Отключено')}
            $buttonsFound=@($connectButtons | Where-Object { $_.Current.HelpText -in $expectedStates -and $_.Current.IsEnabled -and !$_.Current.IsOffscreen })
            if ($buttonsFound.Count -ne 1) { return @{state='manual_pending';reason='no_unique_expected_state_button';observed_connect_buttons=$observed} }
            if (!$invoke) { return @{state='observed';reason=$expected;observed_connect_buttons=$observed} }
            $pattern=$null
            if (!$buttonsFound[0].TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { return @{state='manual_pending';reason='invoke_pattern_unavailable'} }
            $didInvoke=$true
            $pattern.Invoke()
            return @{state='invoked';reason='existing_connected_button'}
        } catch { if ($didInvoke) { return @{state='invoke_uncertain';reason='uia_invoke_exception'} };return @{state='manual_pending';reason='uia_unavailable'} }
    }
    try { if (!(Wait-Job $job -Timeout 8)) { return [pscustomobject]@{state='manual_pending';reason='uia_timeout'} };return @(Receive-Job $job)[-1] }
    finally { Stop-Job $job -ErrorAction SilentlyContinue;Remove-Job $job -Force }
}
try {
    foreach ($p in @($fixtureProfile,$protected,$stage)) { Check (!(Test-Path -LiteralPath $p)) 'Runner is not pristine; refusing existing TER state' }
    Check (!(Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue)) 'Existing TUN adapter is not owned by fixture'
    Check (!(Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Enum\$deviceId")) 'Existing Wintun device is not owned by fixture'
    Check ((Get-FileHash $OldZip).Hash -eq '327a655ac5c66f5210b2e5fc91ecb9c99c7ad5d69c286ba4e9b7e0d9fd36174f') 'Released0.7 baseline ZIP mismatch'
    $nativeShell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $exit0=Invoke-OwnedNativeCheck $nativeShell '-NoLogo -NoProfile -NonInteractive -Command "exit 0"' 5000
    $exit7=Invoke-OwnedNativeCheck $nativeShell '-NoLogo -NoProfile -NonInteractive -Command "exit 7"' 5000
    $timeout=Invoke-OwnedNativeCheck $nativeShell '-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Seconds 10"' 300
    $result.native_exit_contract=[ordered]@{zero=$exit0;nonzero=$exit7;timeout=$timeout}
    $result.native_stale_snapshot_contract=Test-StaleCoreSnapshotObservation $nativeShell
    Check (!$exit0.timed_out -and $exit0.exit -eq 0 -and !$exit7.timed_out -and $exit7.exit -eq 7 -and $timeout.timed_out) 'Actual native exit/timeout contract failed'
    # Deterministic native exit between proof and cleanup; no fixed child-lifetime timer.
    $result.native_exit_between_proof_and_kill_contract=Test-OwnedExitRaceProof $nativeShell
    $result.native_exit_between_proof_and_kill_verified=$true
    $ownsFixtureScope=$true
    New-Item -ItemType Directory -Path $stage | Out-Null
    Expand-Archive $OldZip (Join-Path $stage 'old')
    Expand-Archive $PayloadZip (Join-Path $stage 'fixed')
    & python3 $helper prepare $fixtureProfile; Check ($LASTEXITCODE -eq 0) 'Fixture preparation failed'
    Start-App (Join-Path $stage 'old\TER\TER.exe')
    $until=[DateTime]::UtcNow.AddSeconds(35)
    do {
        & python3 $helper ready $fixtureProfile
        if ($LASTEXITCODE -eq 0) { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $until)
    Check ($LASTEXITCODE -eq 0) 'Ordinary Release schema startup timed out'
    Stop-Fixture
    $publicIp=@(Resolve-DnsName -Name 'www.gstatic.com' -Type A -DnsOnly -NoHostsFile | Where-Object IPAddress)[0].IPAddress
    Check (![string]::IsNullOrWhiteSpace($publicIp)) 'Public control address resolution failed'
    $direct=Http-Probe
    Check ($direct.exit -eq 0 -and $direct.result -eq '204|0') 'Pre-TUN direct HTTPS control failed'
    $result.direct_before=$direct
    $result.direct_dns_before=[ordered]@{default=(Dns-Probe);fixture_upstream=(Dns-Probe '1.1.1.1')}
    foreach ($phase in @('old','fixed')) {
        $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$listener.Start()
        $port=([Net.IPEndPoint]$listener.LocalEndpoint).Port;$listener.Stop()
        & python3 $helper tun-seed $fixtureProfile --port $port
        Check ($LASTEXITCODE -eq 0) 'Synthetic custom freedom seed failed'
        $pre=Join-Path $work 'configPre.json'
        if (Test-Path $pre) { Remove-Item -LiteralPath $pre }
        $exe=Join-Path $stage "$phase\TER\TER.exe"
        Start-App $exe
        $until=[DateTime]::UtcNow.AddSeconds(25)
        do {
            $app.Refresh();Check (!$app.HasExited) 'Exact Release exited during TUN startup'
            $cores=@(Get-LiveAppCoreSnapshots)
            $owned=@($cores | ForEach-Object { $_.TerOwnedRecord })
            $tun=Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue
            if ($cores.Count -eq 2 -and $tun -and (Test-Path $pre)) { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $until)
        Check ($cores.Count -eq 2 -and $tun -and (Test-Path $pre)) 'Actual protected cores/TUN/config not ready'
        $adapterIds=@($tun.ifIndex)
        $routes=@(Get-NetRoute -InterfaceIndex $tun.ifIndex | Select-Object DestinationPrefix,InterfaceIndex)
        $prefixes=@($routes | ForEach-Object DestinationPrefix)
        Check (($prefixes -contains '0.0.0.0/0') -or (($prefixes -contains '0.0.0.0/1') -and ($prefixes -contains '128.0.0.0/1'))) 'No observed TUN default capture routes'
        $selectedRoute=@(Find-NetRoute -RemoteIPAddress $publicIp | Where-Object DestinationPrefix | Select-Object DestinationPrefix,InterfaceIndex)
        Check (@($selectedRoute | Where-Object InterfaceIndex -eq $tun.ifIndex).Count -gt 0) 'Public HTTPS target route does not traverse TUN'
        $cfg=Get-Content -Raw -LiteralPath $pre | ConvertFrom-Json
        $preProcess=@($cores | Where-Object { $_.ExecutablePath -eq (Join-Path $protected 'sing-box.exe') })
        Check ($preProcess.Count -eq 1 -and $preProcess[0].CommandLine -match 'configPre[.]json') 'Running TUN process does not reference expected config'
        $paths=@(Read-DirectPaths $cfg.route)
        $xray=Join-Path $protected 'xray.exe'
        $hasProtected=$paths -contains $xray
        Check (@($paths | Where-Object { $_ -ne $xray -and $_ -like '*\xray.exe' }).Count -gt 0) 'Original core path bypass is missing'
        Check (($phase -eq 'fixed') -eq $hasProtected) 'Old/fixed actual protected image bypass control did not differ'
        foreach ($name in @('xray.exe','sing-box.exe')) {
            $source=@(Get-ChildItem (Join-Path $stage "$phase\TER") -Recurse -File -Filter $name)
            Check ($source.Count -eq 1) 'Ambiguous packaged core'
            Check ((Get-FileHash $source[0].FullName).Hash -eq (Get-FileHash (Join-Path $protected $name)).Hash) 'Actual protected core bytes differ from reviewed ZIP'
        }
        $https=Http-Probe
        $dnsDefault=if ($phase -eq 'fixed') { Dns-Probe } else { $null }
        $dns=@(Get-DnsClientServerAddress -InterfaceIndex $tun.ifIndex | ForEach-Object ServerAddresses)
        $dnsExplicit=if ($phase -eq 'fixed' -and $dns.Count) { Dns-Probe $dns[0] } else { $null }
        if ($phase -eq 'fixed') {
            Check (@($cfg.route.rules | Where-Object { $_.action -eq 'hijack-dns' -and @($_.port) -contains 53 -and @($_.process_path) -contains $xray }).Count -eq 1) 'Protected core port53 DNS hijack must remain enabled'
            $remoteDns=@($cfg.dns.servers | Where-Object tag -eq $cfg.dns.final)
            Check ($remoteDns.Count -eq 1 -and $remoteDns[0].type -eq 'https' -and $remoteDns[0].detour -eq 'proxy' -and $remoteDns[0].server -eq '1.1.1.1' -and (!$remoteDns[0].server_port -or $remoteDns[0].server_port -eq 443)) 'Synthetic freedom remote DNS must use supported proxied DoH443'
        }
        $dnsMetadata=[ordered]@{final=[string]$cfg.dns.final;server_types=@($cfg.dns.servers | ForEach-Object type);server_detours=@($cfg.dns.servers | ForEach-Object detour);hijack_dns_rules=@($cfg.route.rules | Where-Object action -eq 'hijack-dns').Count}
        $result.phases += [ordered]@{dns_config_metadata=$dnsMetadata;phase=$phase;protected_bypass=$hasProtected;core_image_hashes_match=$true;tun_up=($tun.Status -eq 'Up');capture_routes=$routes;https_selected_route=$selectedRoute;https=$https;os_dns_default=$dnsDefault;tun_dns_server_count=$dns.Count;os_dns_via_configured_tun_server=$dnsExplicit}
        if ($phase -eq 'fixed' -and $https.exit -eq 0 -and $https.result -eq '204|0' -and $dnsDefault.ok -and $dnsExplicit.ok) {
            $disconnect=Use-ConnectionButton 'Connected' $true
            $result.ordinary_disconnect=[ordered]@{state=[string]$disconnect.state;reason=[string]$disconnect.reason;verified=$false;observed_connect_buttons=@($disconnect.observed_connect_buttons)}
            Check ($disconnect.state -ne 'invoke_uncertain') 'Ordinary Disconnect invocation result is uncertain'
            if ($disconnect.state -eq 'invoked') {
                $until=[DateTime]::UtcNow.AddSeconds(12)
                do { $remaining=@($owned | Where-Object { Get-Process -Id $_.pid -ErrorAction SilentlyContinue });if (!$remaining.Count) { break };Start-Sleep -Milliseconds 250 } while ([DateTime]::UtcNow -lt $until)
                Check (!$remaining.Count) 'Invoked ordinary Disconnect did not stop owned cores'
                $offHttp=Http-Probe
                Check ($offHttp.exit -eq 0 -and $offHttp.result -eq '204|0' -and (Dns-Probe).ok) 'Ordinary Disconnect did not restore direct HTTPS/OS DNS'
                $result.ordinary_disconnect.verified=$true
            }
        }
        Stop-Fixture
        $after=Http-Probe
        if ($phase -eq 'fixed') { $result.direct_dns_after=[ordered]@{default=(Dns-Probe);fixture_upstream=(Dns-Probe '1.1.1.1')} }
        Check ($after.exit -eq 0 -and $after.result -eq '204|0') 'Post-TUN direct control failed'
        if ($phase -eq 'old') { Check (!($https.exit -eq 0 -and $https.result -eq '204|0')) 'Old negative control passed; causal repair not established' }
        else { Check ($https.exit -eq 0 -and $https.result -eq '204|0' -and $dnsDefault.ok -and $dnsExplicit.ok) 'Fixed TUN HTTPS/OS DNS acceptance failed' }
    }

    # Separate normal profile: TestAll/ApplyChoice deliberately exclude Custom.
    # Original packaged Xray is already an exact direct-bypass path in production config.
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$listener.Start()
    $serverPort=([Net.IPEndPoint]$listener.LocalEndpoint).Port;$listener.Stop()
    $packagedXray=@(Get-ChildItem (Join-Path $stage 'fixed\TER') -Recurse -File -Filter 'xray.exe')
    Check ($packagedXray.Count -eq 1) 'Ambiguous packaged fixture server core'
    # NotStoreConfigHere makes CoreManager copy bin into the profile; GetCoreExecFile and
    # generated process_path bypass refer to THIS original path, not the package path.
    $dataOriginalXray=Join-Path $fixtureProfile 'bin\xray\xray.exe'
    Check (Test-Path -LiteralPath $dataOriginalXray -PathType Leaf) 'Supported original data-path Xray missing'
    Check ((Get-FileHash $dataOriginalXray).Hash -eq (Get-FileHash $packagedXray[0].FullName).Hash) 'Data-path fixture Xray differs from exact reviewed package'
    $originalXray=@(Get-Item -LiteralPath $dataOriginalXray)
    $serverConfig=Join-Path $stage 'gui-loopback-server.json'
    $serverJson=@{log=@{loglevel='none'};inbounds=@(@{tag='ci-loopback-socks';listen='127.0.0.1';port=$serverPort;protocol='socks';settings=@{auth='noauth';udp=$true;ip='127.0.0.1'}});outbounds=@(@{tag='direct';protocol='freedom';settings=@{}})} | ConvertTo-Json -Depth 8
    # Windows PowerShell5.1 Set-Content UTF8 writes a BOM, which Xray rejects.
    [IO.File]::WriteAllText($serverConfig,$serverJson,[Text.UTF8Encoding]::new($false))
    $serverBytes=[IO.File]::ReadAllBytes($serverConfig)
    Check (!($serverBytes.Length -ge 3 -and $serverBytes[0] -eq 239 -and $serverBytes[1] -eq 187 -and $serverBytes[2] -eq 191)) 'Fixture JSON must be UTF8 without BOM'
    $validation=Invoke-OwnedNativeCheck $originalXray[0].FullName ('run -test -c "'+$serverConfig+'"') 5000
    $result.loopback_server=[ordered]@{config_utf8_no_bom=$true;configuration_test_exit=$validation.exit;configuration_test_timed_out=$validation.timed_out;native_handle_owned=$validation.native_handle_owned}
    Check (!$validation.timed_out -and $validation.exit -eq 0) 'Exact packaged Xray rejected or timed out validating synthetic loopback configuration'
    $serverProcess=Start-Process -FilePath $originalXray[0].FullName -ArgumentList @('run','-c',('"'+$serverConfig+'"')) -PassThru -WindowStyle Hidden -RedirectStandardError (Join-Path $stage 'gui-server.stderr') -RedirectStandardOutput (Join-Path $stage 'gui-server.stdout')
    $fixtureServer=@{pid=$serverProcess.Id;path=$originalXray[0].FullName;ticks=$serverProcess.StartTime.ToUniversalTime().Ticks}
    $until=[DateTime]::UtcNow.AddSeconds(5)
    do {
        $ready=$false;$client=[Net.Sockets.TcpClient]::new()
        try { $client.Connect('127.0.0.1',$serverPort);$ready=$true } catch {} finally { $client.Dispose() }
        if (!$ready) { Start-Sleep -Milliseconds 200 }
    } while (!$ready -and [DateTime]::UtcNow -lt $until)
    $serverProcess.Refresh()
    $result.loopback_server.ready=$ready
    $result.loopback_server.exited=$serverProcess.HasExited
    if ($serverProcess.HasExited) { $result.loopback_server.exit_code=$serverProcess.ExitCode }
    try {
        $errorStream=[IO.File]::Open((Join-Path $stage 'gui-server.stderr'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
        $errorReader=[IO.StreamReader]::new($errorStream)
        try { $errorChars=[char[]]::new(4096);$errorCount=$errorReader.Read($errorChars,0,4096);$serverError=[string]::new($errorChars,0,$errorCount) } finally { $errorReader.Dispose() }
        $result.loopback_server.error_category=if ($serverError -match 'invalid character') {'invalid_json_character'} elseif ($serverError -match 'address already in use|Only one usage') {'listen_address_in_use'} elseif ($serverError.Length) {'other_native_error'} else {'none'}
    } catch { $result.loopback_server.error_category='diagnostic_unavailable' }
    Check ($ready -and !$serverProcess.HasExited) 'Exact original loopback fixture server not ready'
    $healthControls=[ordered]@{direct_google=(Head-Probe 'google');loopback_google=(Head-Probe 'google' $serverPort);direct_gstatic=(Head-Probe 'gstatic');loopback_gstatic=(Head-Probe 'gstatic' $serverPort)}
    $result.gui_health_controls_before_on=$healthControls
    Check ((Head-Ok $healthControls.direct_gstatic) -and (Head-Ok $healthControls.loopback_gstatic)) 'Chosen GUI health endpoint must answer strict direct and owned-loopback SOCKS HEAD before ON'
    & python3 $helper gui-seed $fixtureProfile --port $serverPort
    Check ($LASTEXITCODE -eq 0) 'Normal SOCKS GUI seed failed'
    Start-App (Join-Path $stage 'fixed\TER\TER.exe')
    $gui=[ordered]@{state='manual_pending';reason='UIA_not_observed';connect_invoked=$false;disconnect_invoked=$false;verified=$false}
    $result.normal_gui=$gui
    $until=[DateTime]::UtcNow.AddSeconds(25)
    do {
        $off=Use-ConnectionButton 'Disconnected' $false
        if ($off.state -eq 'observed') { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $until)
    $gui.initial_observation=$off
    if ($off.state -eq 'observed') {
        $beforeCores=@(Get-LiveAppCoreSnapshots | ForEach-Object { $r=$_.TerOwnedRecord;"$($r.pid)|$($r.ticks)" })
        $gui.before_core_count=$beforeCores.Count
        $gui.before_tun_adapter_present=($null -ne (Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue))
        $on=Use-ConnectionButton 'Disconnected' $true
        Check ($on.state -eq 'invoked') 'Observed OFF button could not be invoked; no blind retry'
        $gui.connect_invoked=$true
        $until=[DateTime]::UtcNow.AddSeconds(50)
        do {
            $cores=@(Get-LiveAppCoreSnapshots)
            $owned=@($cores | ForEach-Object { $_.TerOwnedRecord })
            $tun=Get-NetAdapter -Name 'singbox_tun' -ErrorAction SilentlyContinue
            $connected=Use-ConnectionButton 'Connected' $false
            if ($cores.Count -eq 2 -and $tun -and $connected.state -eq 'observed') { break }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $until)
        $serverNow=Get-Process -Id $fixtureServer.pid -ErrorAction SilentlyContinue
        $gui.fixture_server=[ordered]@{present=($null -ne $serverNow);identity_matches=$false;properties_readable=$false}
        if ($serverNow) {
            try { $gui.fixture_server.identity_matches=($serverNow.Path -eq $fixtureServer.path -and $serverNow.StartTime.ToUniversalTime().Ticks -eq $fixtureServer.ticks);$gui.fixture_server.properties_readable=$true } catch {}
        }
        $gui.loopback_server_after_on=[ordered]@{google=(Head-Probe 'google' $serverPort);gstatic=(Head-Probe 'gstatic' $serverPort)}
        $gui.no_proxy_after_on=[ordered]@{google=(Head-Probe 'google');gstatic=(Head-Probe 'gstatic')}
        $gui.original_server_bypass_present=$false;$gui.protected_xray_bypass_present=$false
        if (Test-Path -LiteralPath (Join-Path $work 'configPre.json')) {
        $effectivePre=Get-Content -Raw -LiteralPath (Join-Path $work 'configPre.json') | ConvertFrom-Json
        $effectivePaths=@(Read-DirectPaths $effectivePre.route)
        $gui.original_server_bypass_present=($effectivePaths -contains $fixtureServer.path)
        $gui.protected_xray_bypass_present=($effectivePaths -contains (Join-Path $protected 'xray.exe'))
        }
        Check ($gui.original_server_bypass_present -and $gui.protected_xray_bypass_present) 'GUI fixture must use supported original and protected core bypass paths'
        $gui.post_connect_observation=$connected
        $gui.actual_protected_core_count=$cores.Count
        $gui.fresh_core_generation_observed=($cores.Count -eq 2 -and @($owned | Where-Object { $beforeCores -contains "$($_.pid)|$($_.ticks)" }).Count -eq 0)
        $gui.tun_adapter_present=($null -ne $tun)
        $gui.tun_adapter_up=($null -ne $tun -and $tun.Status -eq 'Up')
        $savedGui=Get-Content -Raw -LiteralPath (Join-Path $fixtureProfile 'guiConfigs\guiNConfig.json') | ConvertFrom-Json
        $gui.selected_fixture_profile=($savedGui.IndexId -eq 'ci-gui-socks')
        $gui.saved_tun_enabled=($savedGui.TunModeItem.EnableTun -eq $true)
        $gui.saved_proxy_mode=[int]$savedGui.SystemProxyItem.SysProxyType
        $pingTarget=[string]$savedGui.SpeedTestItem.SpeedPingTestUrl
        $gui.health_target=if ($pingTarget -eq 'https://www.google.com/generate_204') {'google_204'} elseif ($pingTarget -eq 'https://www.gstatic.com/generate_204') {'gstatic_204'} else {'other_or_default'}
        # Only this disposable synthetic app's log, bounded read and allowlisted classes/counts.
        $gui.synthetic_log=[ordered]@{available=$false;real_delay_answered=$null;real_delay_total=$null;http_exception=$false;socket_exception=$false;core_config_failure=$false}
        $ownLog=Join-Path $fixtureProfile ('guiLogs\'+[DateTime]::Now.ToString('yyyy-MM-dd')+'.txt')
        if (Test-Path -LiteralPath $ownLog) {
            $stream=[IO.File]::Open($ownLog,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
            $reader=[IO.StreamReader]::new($stream)
            try {
                if ($stream.Length -gt 65536) { $stream.Seek(-65536,[IO.SeekOrigin]::End) | Out-Null }
                $chars=[char[]]::new(65536);$count=$reader.Read($chars,0,65536);$ownText=[string]::new($chars,0,$count)
                $gui.synthetic_log.available=$true
                $delayMatches=[regex]::Matches($ownText,'real delay results ([0-9]+)/([0-9]+) ok')
                if ($delayMatches.Count) { $m=$delayMatches[$delayMatches.Count-1];$gui.synthetic_log.real_delay_answered=[int]$m.Groups[1].Value;$gui.synthetic_log.real_delay_total=[int]$m.Groups[2].Value }
                $gui.synthetic_log.http_exception=($ownText -match 'HttpRequestException')
                $gui.synthetic_log.socket_exception=($ownText -match 'SocketException')
                $gui.synthetic_log.core_config_failure=($ownText -match 'GenerateClientConfig.*failed|Failed to generate core config')
            } finally { $reader.Dispose() }
        }
        if (!($cores.Count -eq 2 -and $tun -and $connected.state -eq 'observed')) {
            $gui.state='failed';$gui.reason='invoked_connect_did_not_establish_connected_cores_tun'
            $gui.production_socks_health_controls=[ordered]@{available=$false}
            $mainConfigPath=Join-Path $work 'config.json'
            if (Test-Path -LiteralPath $mainConfigPath) {
                $mainConfig=Get-Content -Raw -LiteralPath $mainConfigPath | ConvertFrom-Json
                $proxyOutbounds=@($mainConfig.outbounds | Where-Object tag -eq 'proxy')
                $gui.generated_proxy_metadata=[ordered]@{count=$proxyOutbounds.Count;is_socks=$false;expected_loopback_address=$false;expected_server_port=$false;has_credentials=$false;network_raw=$false;mux_enabled=$false}
                if ($proxyOutbounds.Count -eq 1) {
                    $proxy=$proxyOutbounds[0]
                    $gui.generated_proxy_metadata.is_socks=($proxy.protocol -eq 'socks')
                    $gui.generated_proxy_metadata.expected_loopback_address=($proxy.settings.address -eq '127.0.0.1')
                    $gui.generated_proxy_metadata.expected_server_port=($proxy.settings.port -eq $serverPort)
                    $gui.generated_proxy_metadata.has_credentials=(![string]::IsNullOrWhiteSpace($proxy.settings.user) -or ![string]::IsNullOrWhiteSpace($proxy.settings.pass))
                    $gui.generated_proxy_metadata.network_raw=($proxy.streamSettings.network -eq 'raw')
                    $gui.generated_proxy_metadata.mux_enabled=($proxy.mux.enabled -eq $true)
                }
                $socksInbounds=@($mainConfig.inbounds | Where-Object { $_.protocol -in @('socks','mixed') -and $_.listen -eq '127.0.0.1' -and $_.port -gt 0 -and $_.port -le 65535 })
                if ($socksInbounds.Count -eq 1) {
                    $gui.production_socks_health_controls=[ordered]@{available=$true;google=(Head-Probe 'google' $socksInbounds[0].port);gstatic=(Head-Probe 'gstatic' $socksInbounds[0].port)}
                }
            }
        }
        Check ($cores.Count -eq 2 -and $tun -and $connected.state -eq 'observed') 'Invoked GUI Connect did not establish connected state/cores/TUN'
        $adapterIds=@($tun.ifIndex)
        Check (@($owned | Where-Object { $beforeCores -contains "$($_.pid)|$($_.ticks)" }).Count -eq 0) 'GUI Connect reused pre-connect core generation'
        foreach ($name in @('xray.exe','sing-box.exe')) {
            $source=@(Get-ChildItem (Join-Path $stage 'fixed\TER') -Recurse -File -Filter $name)
            Check ((Get-FileHash $source[0].FullName).Hash -eq (Get-FileHash (Join-Path $protected $name)).Hash) 'GUI actual protected core hash mismatch'
        }
        $guiRoute=@(Find-NetRoute -RemoteIPAddress $publicIp | Where-Object DestinationPrefix | Select-Object DestinationPrefix,InterfaceIndex)
        Check (@($guiRoute | Where-Object InterfaceIndex -eq $tun.ifIndex).Count -gt 0) 'GUI public HTTPS route does not traverse TUN'
        $gui.fresh_core_generation=$true;$gui.core_image_hashes_match=$true;$gui.https_selected_route=$guiRoute
        $gui.https=Http-Probe
        $gui.os_dns_default=Dns-Probe
        $guiDns=@(Get-DnsClientServerAddress -InterfaceIndex $tun.ifIndex | ForEach-Object ServerAddresses)
        Check ($guiDns.Count -gt 0) 'GUI TUN resolver missing'
        $gui.os_dns_tun=Dns-Probe $guiDns[0]
        Check ($gui.https.exit -eq 0 -and $gui.https.result -eq '204|0' -and $gui.os_dns_default.ok -and $gui.os_dns_tun.ok) 'GUI Connect HTTPS/OS DNS failed'
        $disconnect=Use-ConnectionButton 'Connected' $true
        Check ($disconnect.state -eq 'invoked') 'Observed connected GUI button could not be invoked; no blind retry'
        $gui.disconnect_invoked=$true
        $until=[DateTime]::UtcNow.AddSeconds(15)
        do {
            $remaining=@($owned | Where-Object { Get-Process -Id $_.pid -ErrorAction SilentlyContinue })
            $offAgain=Use-ConnectionButton 'Disconnected' $false
            if (!$remaining.Count -and $offAgain.state -eq 'observed') { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $until)
        Check (!$remaining.Count -and $offAgain.state -eq 'observed') 'GUI Disconnect did not stop cores and show disconnected'
        foreach ($id in $adapterIds) {
            Check (!(@(Get-NetRoute -InterfaceIndex $id -ErrorAction SilentlyContinue | Where-Object DestinationPrefix -in @('0.0.0.0/0','0.0.0.0/1','128.0.0.0/1','::/0','::/1','8000::/1'))).Count) 'GUI Disconnect left capture routes'
        }
        $offRoute=@(Find-NetRoute -RemoteIPAddress $publicIp | Where-Object DestinationPrefix)
        Check (!(@($offRoute | Where-Object { $adapterIds -contains $_.InterfaceIndex })).Count) 'GUI Disconnect public route still traverses TUN'
        $offProxy=Get-ItemProperty $proxyPath | Select-Object ProxyEnable,ProxyServer,ProxyOverride,AutoConfigURL
        Check ((ConvertTo-Json $proxyBefore -Compress) -eq (ConvertTo-Json $offProxy -Compress)) 'GUI Disconnect changed system proxy baseline'
        $offDns=@(Get-DnsClientServerAddress | Where-Object { $_.ServerAddresses -and $adapterIds -notcontains $_.InterfaceIndex } | ForEach-Object {"$($_.InterfaceIndex)|$($_.AddressFamily)|$($_.ServerAddresses -join ',')"} | Sort-Object)
        Check (($dnsBefore -join ';') -eq ($offDns -join ';')) 'GUI Disconnect changed physical DNS baseline'
        $gui.capture_routes_removed=$true;$gui.proxy_baseline_preserved=$true;$gui.physical_dns_baseline_preserved=$true
        $gui.direct_after=Http-Probe;$gui.dns_after=Dns-Probe
        Check ($gui.direct_after.exit -eq 0 -and $gui.direct_after.result -eq '204|0' -and $gui.dns_after.ok) 'GUI Disconnect did not restore direct HTTPS/DNS'
        $gui.state='passed';$gui.reason='normal_GUI_ON_OFF';$gui.verified=$true

        # A separate ordinary Auto session: no hooks, new endpoint, or owner profile.
        $autoBaselineRoute=@($offRoute | Select-Object DestinationPrefix,InterfaceIndex)
        $choiceFile=Join-Path $fixtureProfile 'guiConfigs\ter-location.txt'
        Check (!(Test-Path -LiteralPath $choiceFile) -or [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($choiceFile))) 'Fixture is not explicit default Auto'
        $auto=[ordered]@{state='running';default_auto_verified=$true;healthy_hidden_seconds=120;failure_wait_limit_seconds=100;off_observation_seconds=45}
        $result.auto_health_gui=$auto
        $onAgain=Use-ConnectionButton 'Disconnected' $true
        Check ($onAgain.state -eq 'invoked') 'Auto second Connect unavailable'
        $until=[DateTime]::UtcNow.AddSeconds(50)
        do {
            Start-Sleep -Milliseconds 500
            $autoConnected=Use-ConnectionButton 'Connected' $false
            $autoCores=@(Get-LiveAppCoreSnapshots)
        } while (($autoConnected.state -ne 'observed' -or $autoCores.Count -ne 2) -and [DateTime]::UtcNow -lt $until)
        Check ($autoConnected.state -eq 'observed' -and $autoCores.Count -eq 2) 'Auto second Connect failed'
        $autoGeneration=@($autoCores | ForEach-Object { $r=$_.TerOwnedRecord;$script:owned+=$r; "$($r.pid)|$($r.ticks)" } | Sort-Object)
        # Use-ConnectionButton loads these inside its job; the parent has a separate type table.
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $app.Refresh()
        [IntPtr]$mainHandle=$app.MainWindowHandle
        Check ($mainHandle -ne [IntPtr]::Zero) 'Own Auto main window handle is zero'
        $window=[System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)
        $windowPattern=$null
        Check ($window.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern,[ref]$windowPattern)) 'Own window minimize pattern unavailable'
        $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
        Check ($windowPattern.Current.WindowVisualState -eq [System.Windows.Automation.WindowVisualState]::Minimized) 'Own Auto window did not minimize'
        Start-Sleep -Seconds 120
        $app.Refresh();Check (!$app.HasExited) 'Hidden healthy Auto app exited'
        $healthyGeneration=@(Get-LiveAppCoreSnapshots | ForEach-Object { $r=$_.TerOwnedRecord; "$($r.pid)|$($r.ticks)" } | Sort-Object)
        Check (($autoGeneration -join ';') -eq ($healthyGeneration -join ';')) 'Healthy hidden Auto changed core generation'
        $auto.healthy_hidden_https=Http-Probe
        Check ($auto.healthy_hidden_https.exit -eq 0 -and $auto.healthy_hidden_https.result -eq '204|0') 'Hidden Auto healthy HTTPS failed'
        $auto.healthy_hidden_same_generation=$true
        # Only the existing separately owned local SOCKS fixture server is stopped.
        $fixtureHandle=Get-Process -Id $fixtureServer.pid -ErrorAction Stop
        try { $null=$fixtureHandle.Handle;Assert-OwnedIdentity $fixtureHandle $fixtureServer;Stop-VerifiedHandle $fixtureHandle } finally { $fixtureHandle.Dispose() }
        $auto.owned_downstream_stopped=$true
        $until=[DateTime]::UtcNow.AddSeconds(100);$recovered=$false
        do {
            Start-Sleep -Seconds 1
            $afterCores=@(Get-LiveAppCoreSnapshots)
            if ($afterCores.Count -eq 2) {
                $records=@($afterCores | ForEach-Object { $_.TerOwnedRecord })
                $afterGeneration=@($records | ForEach-Object { "$($_.pid)|$($_.ticks)" } | Sort-Object)
                if (($afterGeneration -join ';') -ne ($autoGeneration -join ';')) {
                    $script:owned+=$records
                    $recovered=$true
                }
            }
        } while (!$recovered -and [DateTime]::UtcNow -lt $until)
        Check $recovered 'Auto did not attempt bounded recovery after owned downstream loss'
        $auto.failure_recovery_generation_observed=$true
        # NoConnection's main button means Retry, not Disconnect. Restore ONLY
        # the same owned server, then require healthy Connected before ordinary OFF.
        $serverProcess=Start-Process -FilePath $originalXray[0].FullName -ArgumentList @('run','-c',('"'+$serverConfig+'"')) -PassThru -WindowStyle Hidden -RedirectStandardError (Join-Path $stage 'gui-server-restored.stderr') -RedirectStandardOutput (Join-Path $stage 'gui-server-restored.stdout')
        $fixtureServer=@{pid=$serverProcess.Id;path=$originalXray[0].FullName;ticks=$serverProcess.StartTime.ToUniversalTime().Ticks}
        $readyUntil=[DateTime]::UtcNow.AddSeconds(10)
        do { $probe=Head-Probe 'gstatic' $serverPort;if (!(Head-Ok $probe)) { Start-Sleep -Milliseconds 300 } } while (!(Head-Ok $probe) -and [DateTime]::UtcNow -lt $readyUntil)
        Check (Head-Ok $probe) 'Restored owned SOCKS server not healthy'
        $auto.same_owned_downstream_restored=$true
        $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
        $healthyUntil=[DateTime]::UtcNow.AddSeconds(80)
        do {
            $healthyProbe=Http-Probe
            $healthyState=Use-ConnectionButton 'Connected' $false
            if ($healthyProbe.exit -eq 0 -and $healthyProbe.result -eq '204|0' -and $healthyState.state -eq 'observed') { break }
            Start-Sleep -Seconds 1
        } while ([DateTime]::UtcNow -lt $healthyUntil)
        Check ($healthyProbe.exit -eq 0 -and $healthyProbe.result -eq '204|0' -and $healthyState.state -eq 'observed') 'Restored Auto tunnel not healthy before OFF'
        $auto.off_after_recovered_healthy=$true
        $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
        $until=[DateTime]::UtcNow.AddSeconds(20)
        do { $readyOff=Use-ConnectionButton 'Connected' $false;if ($readyOff.state -ne 'observed') { Start-Sleep -Milliseconds 500 } } while ($readyOff.state -ne 'observed' -and [DateTime]::UtcNow -lt $until)
        Check ($readyOff.state -eq 'observed') 'Auto recovery did not expose ordinary Disconnect'
        Check ((Use-ConnectionButton 'Connected' $true).state -eq 'invoked') 'Auto ordinary Disconnect failed'
        $until=[DateTime]::UtcNow.AddSeconds(45)
        do {
            Start-Sleep -Seconds 1
            $remaining=@(Get-LiveAppCoreSnapshots)
            if ([DateTime]::UtcNow -lt $until.AddSeconds(-35)) { continue } # Allow ordinary bounded CoreStop cleanup.
            Check ($remaining.Count -eq 0) 'Auto resurrected a core after ordinary Disconnect'
        } while ([DateTime]::UtcNow -lt $until)
        # A dormant owned adapter may remain; capture routes must be gone.
        foreach ($id in $adapterIds) { Check (!(@(Get-NetRoute -InterfaceIndex $id -ErrorAction SilentlyContinue | Where-Object DestinationPrefix -in @('0.0.0.0/0','0.0.0.0/1','128.0.0.0/1','::/0','::/1','8000::/1'))).Count) 'Auto Disconnect left capture routes' }
        $autoOffRoute=@(Find-NetRoute -RemoteIPAddress $publicIp | Where-Object DestinationPrefix | Select-Object DestinationPrefix,InterfaceIndex)
        Check ((ConvertTo-Json $autoBaselineRoute -Compress) -eq (ConvertTo-Json $autoOffRoute -Compress)) 'Auto Disconnect changed original route'
        $autoOffProxy=Get-ItemProperty $proxyPath | Select-Object ProxyEnable,ProxyServer,ProxyOverride,AutoConfigURL
        Check ((ConvertTo-Json $proxyBefore -Compress) -eq (ConvertTo-Json $autoOffProxy -Compress)) 'Auto Disconnect changed proxy baseline'
        $autoOffDns=@(Get-DnsClientServerAddress | Where-Object ServerAddresses | ForEach-Object {"$($_.InterfaceIndex)|$($_.AddressFamily)|$($_.ServerAddresses -join ',')"} | Sort-Object)
        Check (($dnsBefore -join ';') -eq ($autoOffDns -join ';')) 'Auto Disconnect changed DNS baseline'
        $auto.no_resurrection_after_disconnect=$true;$auto.state='passed'
    } else { $gui.reason=[string]$off.reason }

} finally {
    try {
        try { Stop-Fixture } finally {
        if ($fixtureServer) {
            $p=Get-Process -Id $fixtureServer.pid -ErrorAction SilentlyContinue
            if ($p) { try { $handle=$p.Handle;Check ($null -ne $handle -and $handle -ne [IntPtr]::Zero) 'Fixture server handle unavailable';Assert-OwnedIdentity $p $fixtureServer;Stop-VerifiedHandle $p } finally { $p.Dispose() } }
        }
        }
        $proxyAfter=Get-ItemProperty $proxyPath | Select-Object ProxyEnable,ProxyServer,ProxyOverride,AutoConfigURL
        Check ((ConvertTo-Json $proxyBefore -Compress) -eq (ConvertTo-Json $proxyAfter -Compress)) 'Fixture changed system proxy'
        $dnsAfter=@(Get-DnsClientServerAddress | Where-Object ServerAddresses | ForEach-Object {"$($_.InterfaceIndex)|$($_.AddressFamily)|$($_.ServerAddresses -join ',')"} | Sort-Object)
        Check (($dnsBefore -join ';') -eq ($dnsAfter -join ';')) 'Fixture left DNS settings changed'
        $result.cleanup_verified=$true
    } finally { $result | ConvertTo-Json -Depth 9 | Set-Content -Encoding UTF8 (Join-Path $env:RUNNER_TEMP 'ter-tun-causal-result.json') }
}
