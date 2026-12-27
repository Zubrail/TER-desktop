"""Project the reviewed stop/quit contract onto the pinned upstream, not a runtime helper."""
from pathlib import Path
import sys
root = Path(sys.argv[1])

def edit(rel, transform):
    p = root / rel
    s = p.read_text()
    if '// TER confirmed stop contract' in s:
        return
    result = transform(s)
    if result == s:
        raise SystemExit('Missing shutdown contract anchor: ' + rel)
    backup = p.with_name(p.name + '.bak')
    if not backup.exists(): backup.write_text(s)
    p.write_text(result + '\n// TER confirmed stop contract\n')

def once(s, old, new):
    if s.count(old) != 1: raise SystemExit('Unexpected shutdown contract anchor: ' + old[:75])
    return s.replace(old, new)

def span(s, start, end, new):
    a = s.index(start); b = s.index(end, a)
    return s[:a] + new + s[b:]

def core(s):
    s = once(s, '        await CoreStop();\n        await Task.Delay(100);',
        '        if (Volatile.Read(ref _exitPrepared) != 0 || Interlocked.Read(ref _exitEpoch) != admissionEpoch) return;\n        _termitusRunningCore.Stopped();\n        if (!await StopOwnedCoreAsync())\n        {\n            await UpdateFunc(true, ResUI.OperationFailed);\n            return;\n        }\n        await Task.Delay(100);')
    a = s.index('    public async Task LoadCore(')
    opening = s.index('\n    {', a) + len('\n    {')
    end = s.index('\n    public async Task<ProcessService?> LoadCoreConfigSpeedtest', opening)
    body_end = s.rfind('\n    }', opening, end)
    body = s[opening:body_end]
    wrapped = '''
        var admissionEpoch = Interlocked.Read(ref _exitEpoch);
        if (!await _coreLifecycleGate.WaitAsync(TimeSpan.FromSeconds(10))) return;
        try
        {
            if (Volatile.Read(ref _exitPrepared) != 0 || Interlocked.Read(ref _exitEpoch) != admissionEpoch) return;
''' + body + '''
        }
        finally { _coreLifecycleGate.Release(); }
'''
    s = s[:opening] + wrapped + s[body_end:]
    s = once(s, '        await CoreStart(mainContext);', '''        if (Volatile.Read(ref _exitPrepared) != 0 || Interlocked.Read(ref _exitEpoch) != admissionEpoch) return;
        await CoreStart(mainContext);
        if (Interlocked.Read(ref _exitEpoch) != admissionEpoch) { await StopOwnedCoreAsync(); return; }''')
    s = once(s, '        await CoreStartPreService(preContext);', '''        await CoreStartPreService(preContext);
        if (Interlocked.Read(ref _exitEpoch) != admissionEpoch) { await StopOwnedCoreAsync(); return; }''')
    s = once(s, '    public async Task LoadCore(', '''    private readonly SemaphoreSlim _coreLifecycleGate = new(1, 1);
    private int _exitPrepared;
    private long _exitEpoch;
    internal void CancelExitPreparation() => Volatile.Write(ref _exitPrepared, 0);

    public async Task LoadCore(''')
    return span(s, '    public async Task CoreStop()', '    /// <summary>\n    /// TER connection guard:', '''    public async Task<bool> CoreStop(bool prepareExit = false)
    {
        if (prepareExit)
        {
            Interlocked.Exchange(ref _exitPrepared, 1);
            Interlocked.Increment(ref _exitEpoch);
        }
        _termitusRunningCore.Stopped();
        if (!await _coreLifecycleGate.WaitAsync(TimeSpan.FromSeconds(10))) return false;
        try { return await StopOwnedCoreAsync(); }
        finally { _coreLifecycleGate.Release(); }
    }

    private async Task<bool> StopOwnedCoreAsync()
    {
        bool privileged = !_linuxSudo || !Utils.IsMacOS()
            || _processService is TermitusMacProcess || _processPreService is TermitusMacProcess;
        if (_linuxSudo && !Utils.IsMacOS())
        {
            try { privileged = await CoreAdminManager.Instance.TryStopOwnedPrivilegedCoreAsync(); }
            catch (Exception) { privileged = false; }
        }
        var main = _processService;
        var pre = _processPreService;
        async Task<bool> StopOwned(ProcessService? owned)
        {
            if (owned == null) return true;
            try
            {
                await owned.StopAsync();
                if (!owned.HasExited) return false;
                owned.Dispose();
                return true;
            }
            catch (Exception) { return false; }
        }
        var mainStopped = await StopOwned(main);
        var preStopped = await StopOwned(pre); // independent even when main failed
        if (mainStopped && ReferenceEquals(main, _processService)) _processService = null;
        else if (!ReferenceEquals(main, _processService)) mainStopped = false;
        if (preStopped && ReferenceEquals(pre, _processPreService)) _processPreService = null;
        else if (!ReferenceEquals(pre, _processPreService)) preStopped = false;
        var stopped = privileged && mainStopped && preStopped;
        if (stopped) _linuxSudo = false;
        else { try { Logging.SaveLog("TER core cleanup not confirmed; owned references retained for retry"); } catch { } }
        return stopped;
    }

''')

def app(s):
    s = span(s, '    public async Task AppExitAsync(bool needShutdown)', '    public void Shutdown(bool byUser)', '''    private readonly object _appExitGate = new();
    private Task<bool>? _appExitTask;

    public async Task<bool> AppExitAsync(bool needShutdown)
    {
        Task<bool> exit;
        lock (_appExitGate)
        {
            if (_appExitTask == null || (_appExitTask.IsCompleted
                && (!_appExitTask.IsCompletedSuccessfully || !_appExitTask.Result)))
                _appExitTask = PrepareExitCoreAsync();
            exit = _appExitTask;
        }
        try
        {
            var stopped = await exit;
            if (stopped && needShutdown) Shutdown(true); // already confirmed, no second OnClosing cleanup
            return stopped;
        }
        catch (Exception) { return false; }
    }

    private async Task<bool> PrepareExitCoreAsync()
    {
        try
        {
            Logging.SaveLog("AppExitAsync Begin");
            await SysProxyHandler.UpdateSysProxy(_config, true);
            AppEvents.AppExitRequested.Publish();
            await Task.Delay(50);
            await ConfigHandler.SaveConfig(_config);
            await ProfileExManager.Instance.SaveTo();
            await StatisticsManager.Instance.SaveTo();
        }
        catch (Exception) { /* Persistence failure must not skip cleanup. */ }
        try
        {
            if (!await CoreManager.Instance.CoreStop(prepareExit: true))
            {
                CoreManager.Instance.CancelExitPreparation();
                NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
                return false;
            }
            StatisticsManager.Instance.Close();
            Logging.SaveLog("AppExitAsync End");
            return true;
        }
        catch (Exception)
        {
            CoreManager.Instance.CancelExitPreparation();
            return false;
        }
    }

''')
    return once(s, '''        ProcUtils.RebootAsAdmin();
        await AppManager.Instance.AppExitAsync(true);''', '''        if (!await CoreManager.Instance.CoreStop()) return;
        if (ProcUtils.RebootAsAdmin() && !await AppManager.Instance.AppExitAsync(true)) return;''')

edit('ServiceLib/Manager/CoreManager.cs', core)
edit('ServiceLib/Manager/AppManager.cs', app)
edit('v2rayN.Desktop/App.axaml.cs', lambda s: once(s,
    '        await AppManager.Instance.AppExitAsync(false);\n        AppManager.Instance.Shutdown(true);',
    '        if (await AppManager.Instance.AppExitAsync(false)) AppManager.Instance.Shutdown(true);'))

def window(s):
    s = once(s, '''                await AppManager.Instance.AppExitAsync(false);
                break;''', '''                e.Cancel = true; // must be set before the async boundary
                if (await AppManager.Instance.AppExitAsync(false))
                {
                    _blCloseByUser = true;
                    Shutdown(true);
                }
                break;''')
    s = once(s, '''            _blCloseByUser = true;
            StorageUI();

            await AppManager.Instance.AppExitAsync(true);''', '''            StorageUI();
            if (!await AppManager.Instance.AppExitAsync(false)) return;
            _blCloseByUser = true;
            AppManager.Instance.Shutdown(true);''')
    return s
edit('v2rayN.Desktop/Views/MainWindow.axaml.cs', window)
edit('ServiceLib/ViewModels/BackupAndRestoreViewModel.cs', lambda s: once(s,
    '            await AppManager.Instance.AppExitAsync(false);',
    '            if (!await AppManager.Instance.AppExitAsync(false)) return;'))
edit('ServiceLib/ViewModels/CheckUpdateViewModel.cs', lambda s: once(once(s,
    '            var id = ProcUtils.ProcessStart(upgradeFileName, fileName, Utils.StartupPath());',
    '            if (!await CoreManager.Instance.CoreStop()) return;\n            var id = ProcUtils.ProcessStart(upgradeFileName, fileName, Utils.StartupPath());'),
    '                await AppManager.Instance.AppExitAsync(true);',
    '                if (!await AppManager.Instance.AppExitAsync(true)) return;'))


def admin(s):
    anchor = '    public async Task KillProcessAsLinuxSudo()'
    addition = """    public async Task<bool> TryStopOwnedPrivilegedCoreAsync()
    {
        var ownedPid = _linuxSudoPid;
        if (ownedPid <= 1) return false;
        await KillProcessAsLinuxSudo(); // existing helper/protocol, no installation or new signals
        if (TermitusMacCore.PidExitConfirmed(ownedPid)) return true;
        _linuxSudoPid = ownedPid; // retain identity for an explicit retry
        return false;
    }

"""
    return once(s, anchor, addition + anchor)
edit('ServiceLib/Manager/CoreAdminManager.cs', admin)
