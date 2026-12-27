"""Compile actual prepared caller methods against fault-injected local stubs.
Run apply-changes.sh first. No app, network, root helper or owner process is used.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
ROOT=Path(__file__).resolve().parents[2]
UP=ROOT/'upstream/v2rayN'
def method(path, signature):
 s=(UP/path).read_text();a=s.index(signature);b=s.index('{',a);depth=1;i=b+1
 while depth:
  depth += (s[i]=='{')-(s[i]=='}');i+=1
 return s[a:i]
FIXTURE=r'''
using System;using System.Linq;using System.Collections.Generic;using System.Threading;using System.Threading.Tasks;
class ProcessService {public bool Alive=true,Fail;public int Stops,Disposals;public TaskCompletionSource? Hold;public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);public virtual bool HasExited=>!Alive;public virtual async Task StopAsync(){Stops++;Entered.TrySetResult();if(Hold!=null)await Hold.Task;if(Fail)throw new Exception("synthetic");Alive=false;}public void Dispose(){Disposals++;}}
class TermitusMacProcess:ProcessService{}
static class Utils {public static bool IsMacOS()=>false;public static bool IsWindows()=>false;public static string GetBinConfigPath(string s)=>s;public static string GetRuntimeInfo()=>"runtime";}
class CoreAdminManager {public static CoreAdminManager Instance=new();public bool Fail=true;public Task<bool> TryStopOwnedPrivilegedCoreAsync()=>Fail?Task.FromException<bool>(new Exception("helper denied")):Task.FromResult(true);}
class RunProof {public int Starts;public void Stopped(){}public void Started(string id,bool alive){Starts++;}}
static class Logging {public static void SaveLog(string s){}public static void SaveLog(string s,Exception e){}}
static class ResUI {public const string OperationFailed="failed",CheckServerSettings="settings",StartService="start";}
class Node {public string IndexId="fixture";public string GetSummary()=>"fixture";}
class CoreConfigContext {public Node Node=new();public bool IsTunEnabled;public int RunCoreType;}
static class Global {public const string CoreConfigFileName="fixture.json";}
class Result {public bool Success=true;public string Msg="fixture";}
static class CoreConfigHandler {public static TaskCompletionSource? Hold;public static TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);public static async Task<Result> GenerateClientConfig(CoreConfigContext c,string path){Entered.TrySetResult();if(Hold!=null)await Hold.Task;return new();}}
static class WindowsUtils {public static Task RemoveTunDevice()=>Task.CompletedTask;}
class CoreManager {
 public static CoreManager Instance=new();public ProcessService? _processService,_processPreService;public bool _linuxSudo;RunProof _termitusRunningCore=new();public int Starts;public TaskCompletionSource? HoldStart;public TaskCompletionSource StartEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);public int ProofStarts=>_termitusRunningCore.Starts;readonly SemaphoreSlim _coreLifecycleGate=new(1,1);int _exitPrepared;long _exitEpoch;public bool ExitPrepared=>Volatile.Read(ref _exitPrepared)!=0;
 // CANCEL_EXIT
 Task UpdateFunc(bool fail,string text)=>Task.CompletedTask;async Task CoreStart(CoreConfigContext c){Starts++;StartEntered.TrySetResult();if(HoldStart!=null)await HoldStart.Task;_processService=new ProcessService();}Task WaitForProxyPort(CoreConfigContext? c)=>Task.CompletedTask;Task CoreStartPreService(CoreConfigContext? c)=>Task.CompletedTask;bool? TermitusCoreAlive()=>true;
 // CORE_STOP
 // OWNED_STOP
 // LOAD_CORE
}
static class SysProxyHandler {public static Task UpdateSysProxy(object c,bool x)=>Task.CompletedTask;}
static class ConfigHandler {public static bool Fail;public static Task SaveConfig(object c)=>Fail?Task.FromException(new Exception("save")):Task.CompletedTask;}
class ProfileExManager {public static ProfileExManager Instance=new();public Task SaveTo()=>Task.CompletedTask;}
class StatisticsManager {public static StatisticsManager Instance=new();public int Closes;public Task SaveTo()=>Task.CompletedTask;public void Close(){Closes++;}}
class NoticeManager {public static NoticeManager Instance=new();public TaskCompletionSource Blocked=new(TaskCreationOptions.RunContinuationsAsynchronously);public bool Fail;public void Enqueue(string s){if(Fail)throw new Exception("notice failed");Blocked.TrySetResult();}}
static class AppEvents {public static class AppExitRequested {public static void Publish(){}}}
static class ProcUtils {public static int Starts;public static bool RebootAsAdmin(){Starts++;return true;}}
class AppManager {
 public static AppManager Instance=new();object _config=new();readonly object _appExitGate=new();Task<bool>? _appExitTask;public int RunningCoreType;public int Shutdowns;public bool ConfirmedClose;public TaskCompletionSource Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
 public void Shutdown(bool user){ConfirmedClose=user;Shutdowns++;Done.TrySetResult();}
 // APP_EXIT
 // PREPARE_EXIT
 // REBOOT
}
class Popover {public int Hides;public void Hide(){Hides++;}}
static class TermitusTrayWin {public static int Stops;public static void Stop(){Stops++;}}
class UpdateVm {
 public bool _updateQuitPending=true,UpdateBusyStage=true;public string UpdateStatusText="";public TaskCompletionSource Changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
 enum UpdateStage {Failed} void OnUi(Action action)=>action();void SetUpdateStage(UpdateStage stage){UpdateBusyStage=false;Changed.TrySetResult();}
 class Loc {public const string UpdateStageFailed="failed";}
 // UPDATE_QUIT_FAILED
}
class Tray {public static UpdateVm _vm=new();static Popover _popover=new();public static int Stops;static void Stop(){Stops++;}
 // TRAY_QUIT
}
class NativeMenu {
 // MENU_QUIT
 public void Fire()=>MenuExit_Click(null,EventArgs.Empty);
}
enum WindowCloseReason {OwnerWindowClosing,WindowClosing,ApplicationShutdown,OSShutdown}
class WindowClosingEventArgs:EventArgs {public WindowCloseReason CloseReason;public bool Cancel;}
class WindowBase {protected virtual void OnClosing(WindowClosingEventArgs e){}}
class Window:WindowBase {bool _blCloseByUser;void ShowHideWindow(bool show){}void Shutdown(bool user)=>AppManager.Instance.Shutdown(user);
 // WINDOW_CLOSING
 public WindowClosingEventArgs Fire(){var e=new WindowClosingEventArgs{CloseReason=WindowCloseReason.ApplicationShutdown};OnClosing(e);return e;}
}
class Proof {
 static void Need(bool b,string text){if(!b)throw new Exception(text);}
 static async Task Main(string[] args){
 var mode=args[0];var core=CoreManager.Instance;var main=new ProcessService();var pre=new ProcessService();core._processService=main;core._processPreService=pre;
 if(mode=="ordinary-update-state"){Tray._vm._updateQuitPending=false;Tray._vm.UpdateQuitFailed();Need(Tray._vm.UpdateBusyStage,"Ordinary Quit changed an unrelated download");return;}
 if(mode=="quit-versus-load"){
  CoreConfigHandler.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
  var load=core.LoadCore(new(),null);await CoreConfigHandler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
  var stop=core.CoreStop(prepareExit:true);Need(core.ExitPrepared,"Exit flag not set before waiting for load");
  CoreConfigHandler.Hold.SetResult();await load;Need(await stop,"Exit failed after admitted load drained");
  Need(core.Starts==0,"Pending load started after exit preparation");
  await core.LoadCore(new(),null);Need(core.Starts==0,"Queued load bypassed prepared exit");
  core.CancelExitPreparation();await core.LoadCore(new(),null);Need(core.Starts==1,"Explicit retry blocked after cancelled exit");return;
 }
 if(mode=="cancelled-exit-versus-start"){
  core.HoldStart=new(TaskCreationOptions.RunContinuationsAsynchronously);
  var load=core.LoadCore(new(),null);await core.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
  var stop=core.CoreStop(prepareExit:true);core.CancelExitPreparation();core.HoldStart.SetResult();
  await load;Need(await stop,"Pending start cleanup failed");Need(core.ProofStarts==0,"Cancelled exit resurrected an earlier admitted startup proof");Need(core._processService==null,"Pending admitted child escaped cleanup");return;
 }
 if(mode=="duplicate-exit"||mode=="duplicate-exit-failure"){
  main.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);main.Fail=mode=="duplicate-exit-failure";
  var first=AppManager.Instance.AppExitAsync(false);var second=AppManager.Instance.AppExitAsync(false);
  await main.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));main.Hold.SetResult();var results=await Task.WhenAll(first,second);
  Need(results.All(x=>x==!main.Fail),"Duplicate exit did not share actual outcome");Need(main.Stops==1&&pre.Stops==1,"Duplicate exit repeated cleanup");
  if(main.Fail){main.Fail=false;Need(await AppManager.Instance.AppExitAsync(false),"Explicit exit retry did not recover");Need(main.Stops==2,"Failed cached outcome prevented retry");}
  else Need(core.ExitPrepared,"Successful duplicate exit cleared preparation");return;
 }
 if(mode.Contains("fail")||mode.Contains("blocked"))main.Fail=true;
 if(mode=="notice-fail")NoticeManager.Instance.Fail=true;
 if(mode=="pre-fail")pre.Fail=true;
 if(mode=="both-fail")pre.Fail=true;
 if(mode=="independent"||mode=="both-fail"||mode=="retry")main.Fail=true;
 if(mode=="privileged"){core._linuxSudo=true;Need(!await core.CoreStop(),"Unconfirmed privileged exit succeeded");Need(main.Stops==1&&pre.Stops==1,"Privileged failure skipped owned children");Need(core._linuxSudo,"Privileged identity lost");CoreAdminManager.Instance.Fail=false;Need(await core.CoreStop(),"Privileged manual retry blocked");return;}
 if(mode=="independent"||mode=="pre-fail"||mode=="both-fail"||mode=="retry"||mode=="success"){
  var ok=await core.CoreStop();Need(ok==(mode=="success"),"Incorrect stop result");
  Need(main.Stops==1&&pre.Stops==1,"Both owned services were not attempted independently");
  Need(main.Disposals==(main.Fail?0:1)&&pre.Disposals==(pre.Fail?0:1),"Failed reference was disposed");
  Need((core._processService==main)==main.Fail,"Failed main reference lost");
  Need((core._processPreService==pre)==pre.Fail,"Failed pre reference lost");
  if(mode=="retry"){main.Fail=false;Need(await core.CoreStop(),"Manual retry did not complete");}
 }else if(mode=="load-blocked"){
  await core.LoadCore(new(),null);Need(core.Starts==0,"Replacement started after failed cleanup");
 }else if(mode=="restart-blocked"){
  await AppManager.Instance.RebootAsAdmin();Need(ProcUtils.Starts==0,"Restart launched before cleanup");Need(AppManager.Instance.Shutdowns==0,"Failed restart quit old app");
 }else if(mode=="exit-fail"||mode=="exit-save"||mode=="notice-fail"){
  ConfigHandler.Fail=mode=="exit-save";var ok=await AppManager.Instance.AppExitAsync(true);
  Need(ok==(mode=="exit-save"),"AppExit result incorrect");Need(core.ExitPrepared==ok,"Failed exit did not restore explicit connection retry");Need(AppManager.Instance.Shutdowns==(ok?1:0),"AppExit falsely shut down");if(ok)Need(AppManager.Instance.ConfirmedClose,"Confirmed exit re-entered asynchronous cleanup");
  Need(main.Stops==1&&pre.Stops==1,"Persistence failure skipped independent cleanup");Need(StatisticsManager.Instance.Closes==(ok?1:0),"Statistics closed after failed cleanup");
 }else if(mode.StartsWith("tray")){
  Tray.QuitApp();if(main.Fail){await NoticeManager.Instance.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));await Tray._vm.Changed.Task.WaitAsync(TimeSpan.FromSeconds(3));}else await AppManager.Instance.Done.Task.WaitAsync(TimeSpan.FromSeconds(3));
  Need(Tray.Stops==(main.Fail?0:1)&&TermitusTrayWin.Stops==(main.Fail?0:1),"Failed Quit removed retry controls");
  Need(Tray._vm.UpdateBusyStage==!main.Fail,"Failed update Quit did not enable retry");Need(AppManager.Instance.Shutdowns==(main.Fail?0:1),"Tray false success");
 }else if(mode.StartsWith("menu")){
  new NativeMenu().Fire();if(main.Fail)await NoticeManager.Instance.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));else await AppManager.Instance.Done.Task.WaitAsync(TimeSpan.FromSeconds(3));Need(AppManager.Instance.Shutdowns==(main.Fail?0:1),"Native menu false success");
 }else if(mode=="window-blocked"){
  var e=new Window().Fire();Need(e.Cancel,"Closing not cancelled before await");await NoticeManager.Instance.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));Need(AppManager.Instance.Shutdowns==0,"Failed window close shutdown");
 }
 Console.WriteLine("PASS "+mode);
 }
}
'''
class QuitContractTests(unittest.TestCase):
 @classmethod
 def setUpClass(cls):
  substitutions={'CORE_STOP':('ServiceLib/Manager/CoreManager.cs','    public async Task<bool> CoreStop('),'OWNED_STOP':('ServiceLib/Manager/CoreManager.cs','    private async Task<bool> StopOwnedCoreAsync()'),'LOAD_CORE':('ServiceLib/Manager/CoreManager.cs','    public async Task LoadCore('),'APP_EXIT':('ServiceLib/Manager/AppManager.cs','    public async Task<bool> AppExitAsync('),'PREPARE_EXIT':('ServiceLib/Manager/AppManager.cs','    private async Task<bool> PrepareExitCoreAsync()'),'REBOOT':('ServiceLib/Manager/AppManager.cs','    public async Task RebootAsAdmin()'),'TRAY_QUIT':('v2rayN.Desktop/Common/TermitusTray.cs','    public static async void QuitApp()'),'MENU_QUIT':('v2rayN.Desktop/App.axaml.cs','    private async void MenuExit_Click('),'WINDOW_CLOSING':('v2rayN.Desktop/Views/MainWindow.axaml.cs','    protected override async void OnClosing('),'UPDATE_QUIT_FAILED':('ServiceLib/ViewModels/TermitusHomeViewModel.Update.cs','    public void UpdateQuitFailed()')}
  code=FIXTURE
  core_source=(UP/'ServiceLib/Manager/CoreManager.cs').read_text()
  code=code.replace('// CANCEL_EXIT',next(line for line in core_source.splitlines() if 'internal void CancelExitPreparation()' in line))
  for key,(path,signature) in substitutions.items():code=code.replace('// '+key,method(path,signature))
  host=Path(shutil.which('dotnet') or Path.home()/'.dotnet/dotnet').resolve();cls.host=host;version=lambda p:tuple(int(n) for n in p.name.split('.') if n.isdigit());sdk=max((host.parent/'sdk').iterdir(),key=version);refs=max((host.parent/'packs/Microsoft.NETCore.App.Ref').iterdir(),key=version)/'ref/net10.0';runtime=max((host.parent/'shared/Microsoft.NETCore.App').iterdir(),key=version).name
  cls.temp=tempfile.TemporaryDirectory(prefix='ter-quit-contract-');cls.addClassCleanup(cls.temp.cleanup);folder=Path(cls.temp.name);cs=folder/'Proof.cs';cs.write_text(code);cls.dll=folder/'Proof.dll';run=subprocess.run([str(host),'exec',str(sdk/'Roslyn/bincore/csc.dll'),'-nologo','-t:exe','-out:'+str(cls.dll),*['-r:'+str(p) for p in refs.glob('*.dll')],str(cs)],capture_output=True,text=True,timeout=30)
  if run.returncode:raise AssertionError(run.stdout+run.stderr)
  cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net10.0','framework':{'name':'Microsoft.NETCore.App','version':runtime}}}))
 def check(self,scenario):
  run=subprocess.run([str(self.host),str(self.dll),scenario],capture_output=True,text=True,timeout=6);self.assertEqual(run.returncode,0,run.stdout+run.stderr)
 def test_privileged_failure_still_attempts_both_and_can_retry(self):self.check('privileged')
 def test_notice_failure_does_not_escape_app_exit(self):self.check('notice-fail')
 def test_non_pending_update_is_not_changed_by_failed_quit(self):self.check('ordinary-update-state')
 def test_pending_and_queued_loads_cannot_outlive_successful_exit(self):self.check('quit-versus-load')
 def test_cancelled_exit_does_not_resurrect_earlier_admitted_start(self):self.check('cancelled-exit-versus-start')
 def test_concurrent_exit_requests_share_success_without_repeating_cleanup(self):self.check('duplicate-exit')
 def test_concurrent_failed_exit_requests_allow_one_manual_retry(self):self.check('duplicate-exit-failure')
 def test_main_failure_still_attempts_pre(self):self.check('independent')
 def test_pre_failure_preserves_its_reference(self):self.check('pre-fail')
 def test_both_failures_preserve_both(self):self.check('both-fail')
 def test_success_clears_confirmed_owned_references(self):self.check('success')
 def test_explicit_retry_uses_retained_reference(self):self.check('retry')
 def test_failed_cleanup_blocks_replacement_start(self):self.check('load-blocked')
 def test_failed_cleanup_blocks_admin_restart(self):self.check('restart-blocked')
 def test_app_exit_failure_does_not_shutdown_or_close_statistics(self):self.check('exit-fail')
 def test_persistence_failure_still_cleans_and_exits(self):self.check('exit-save')
 def test_tray_failure_keeps_retry_controls(self):self.check('tray-fail')
 def test_tray_success_quits_normally(self):self.check('tray-success')
 def test_native_menu_failure_does_not_shutdown(self):self.check('menu-fail')
 def test_native_menu_success_quits_normally(self):self.check('menu-success')
 def test_window_close_cancels_before_await_and_keeps_control(self):self.check('window-blocked')
 def test_all_other_actual_restart_paths_check_cleanup(self):
  restore=(UP/'ServiceLib/ViewModels/BackupAndRestoreViewModel.cs').read_text();self.assertIn('if (!await AppManager.Instance.AppExitAsync(false)) return;',restore)
  upgrade=(UP/'ServiceLib/ViewModels/CheckUpdateViewModel.cs').read_text();self.assertLess(upgrade.index('if (!await CoreManager.Instance.CoreStop()) return;'),upgrade.index('var id = ProcUtils.ProcessStart'))
  tun=(UP/'ServiceLib/ViewModels/TermitusHomeViewModel.Tun.cs').read_text();self.assertLess(tun.index('if (!await CoreManager.Instance.CoreStop())'),tun.index('started = ProcUtils.RebootAsAdmin();'))
  update=(UP/'ServiceLib/ViewModels/TermitusHomeViewModel.Update.cs').read_text();self.assertIn('if (!await CoreManager.Instance.CoreStop())',update);self.assertLess(update.index('await PreUpdateCleanupAsync();'),update.index('if (!TermitusUpdater.ArmSwap())'))
if __name__=='__main__':unittest.main()
