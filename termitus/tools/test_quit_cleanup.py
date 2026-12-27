"""Fault-inject the original upstream AppExitAsync after the actual overlay patch.
No app, core, network, NuGet restore or installed user state is involved.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = r'''
using System; using System.Threading.Tasks;
static class State {
 public static string Fault=""; public static int Stops, Shutdowns;
 public static TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
 public static Task Save(string phase)=>Fault==phase?Task.FromException(new Exception("synthetic")):Task.CompletedTask;
}
static class Logging {public static void SaveLog(string text){}}
static class SysProxyHandler {public static Task UpdateSysProxy(object config,bool force)=>State.Save("proxy");}
static class AppEvents {public static class AppExitRequested {public static void Publish(){}}}
static class ConfigHandler {public static Task SaveConfig(object config)=>State.Save("config");}
class ProfileExManager {public static ProfileExManager Instance=new();public Task SaveTo()=>State.Save("profiles");}
class StatisticsManager {public static StatisticsManager Instance=new();public Task SaveTo()=>State.Save("statistics");public void Close(){}}
class CoreManager {public static CoreManager Instance=new();public async Task CoreStop(){State.Stops++; await State.Release.Task;}}
class Proof {
 object _config=new(); public void Shutdown(bool byUser){State.Shutdowns++;}
 // ACTUAL_METHOD
 static void Need(bool b,string text){if(!b)throw new Exception(text);}
 static async Task Main(string[] args){
 State.Fault=args[0];var p=new Proof();var exit=p.AppExitAsync(args[1]=="true");
 await Task.Delay(150);
 Need(State.Stops==1,"Save failure skipped CoreStop");
 Need(!exit.IsCompleted,"Exit returned while CoreStop was still pending");
 Need(State.Shutdowns==0,"Shutdown occurred before awaited cleanup");
 State.Release.SetResult();await exit;
 Need(State.Stops==1,"CoreStop duplicated");
 Need(State.Shutdowns==(args[1]=="true"?1:0),"needShutdown semantics changed");
 Console.WriteLine("PASS");
 }
}
'''

class QuitCleanupTests(unittest.TestCase):
 @classmethod
 def setUpClass(cls):
  cls.temp=tempfile.TemporaryDirectory(prefix='ter-quit-cleanup-');cls.addClassCleanup(cls.temp.cleanup)
  folder=Path(cls.temp.name); target=folder/'ServiceLib/Manager/AppManager.cs';target.parent.mkdir(parents=True)
  original=(ROOT/'termitus/tools/fixtures/AppExitAsync.upstream.cs').read_text();target.write_text(original + '\n    public void Shutdown(bool byUser) {}\n')
  script=(ROOT/'apply-changes.sh').read_text()
  begin='# BEGIN TER QUIT CLEANUP\n';end='# END TER QUIT CLEANUP'
  if begin in script:
   block=script.split(begin,1)[1].split(end,1)[0]
   prelude='set -euo pipefail\nROOT="$1"\nbackup(){ [ -f "$1.bak" ] || cp "$1" "$1.bak"; }\n'
   for _ in range(2):
    run=subprocess.run(['/bin/bash','-c',prelude+block,'patch',str(folder)],capture_output=True,text=True,timeout=10)
    if run.returncode:raise AssertionError(run.stdout+run.stderr)
  method=target.read_text().split('\n    public void Shutdown',1)[0]; cls.method=method
  host=Path(shutil.which('dotnet') or Path.home()/'.dotnet/dotnet').resolve();cls.host=host
  version=lambda p:tuple(int(n) for n in p.name.split('.') if n.isdigit())
  sdk=max((host.parent/'sdk').iterdir(),key=version)
  refs=max((host.parent/'packs/Microsoft.NETCore.App.Ref').iterdir(),key=version)/'ref/net10.0'
  runtime=max((host.parent/'shared/Microsoft.NETCore.App').iterdir(),key=version).name
  cs=folder/'Proof.cs';cs.write_text(FIXTURE.replace('// ACTUAL_METHOD',method));cls.dll=folder/'Proof.dll'
  run=subprocess.run([str(host),'exec',str(sdk/'Roslyn/bincore/csc.dll'),'-nologo','-t:exe','-out:'+str(cls.dll),*['-r:'+str(p) for p in refs.glob('*.dll')],str(cs)],capture_output=True,text=True,timeout=30)
  if run.returncode:raise AssertionError(run.stdout+run.stderr)
  cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net10.0','framework':{'name':'Microsoft.NETCore.App','version':runtime}}}))
 def check(self,phase,shutdown=True):
  run=subprocess.run([str(self.host),str(self.dll),phase,str(shutdown).lower()],capture_output=True,text=True,timeout=5)
  self.assertEqual(run.returncode,0,run.stdout+run.stderr)
 def test_config_save_failure_still_awaits_cleanup(self):self.check('config')
 def test_profile_save_failure_still_awaits_cleanup(self):self.check('profiles')
 def test_statistics_save_failure_still_awaits_cleanup(self):self.check('statistics')
 def test_proxy_failure_still_awaits_cleanup(self):self.check('proxy')
 def test_normal_exit_awaits_cleanup(self):self.check('none')
 def test_caller_owned_shutdown_is_preserved(self):self.check('config',False)

if __name__=='__main__':unittest.main()
