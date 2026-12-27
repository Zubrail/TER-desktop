"""Compile actual projected ProcessService; kill only fixture-owned /bin/sleep children.
No app, core, network, restore, live user state or global process enumeration.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
ROOT=Path(__file__).resolve().parents[2]
FIXTURE=r'''
using System;using System.Text;using System.Linq;using System.Collections.Generic;using System.Diagnostics;using System.Threading;using System.Threading.Tasks;
namespace ServiceLib.Services {
// The production class resolves Process to this subclass only in this test assembly.
// Real OS children are started by base.Start; only Kill delivery is fault-injected.
class Process : System.Diagnostics.Process {
 public static string Mode="normal";public static List<Process> Owned=[];
 public new bool Start(){var result=base.Start();Owned.Add(this);return result;}
 public new void Kill(){if(Mode=="noop")return;if(Mode=="denied")throw new System.ComponentModel.Win32Exception(5,"synthetic kill failure");base.Kill();}
 public new void Kill(bool tree){if(Mode=="noop")return;if(Mode=="denied")throw new System.ComponentModel.Win32Exception(5,"synthetic kill failure");base.Kill(tree);}
 public async Task Cleanup(){try{if(!base.HasExited)base.Kill(true);await base.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}catch(InvalidOperationException){}base.Dispose();}
}
static class Utils {public static bool IsNonWindows()=>!OperatingSystem.IsWindows();}
static class Extensions {public static bool IsNotEmpty(this string s)=>!string.IsNullOrEmpty(s);}
// ACTUAL_CLASS
class Proof {
 static void Need(bool b,string text){if(!b)throw new Exception(text);}
 static async Task Main(string[] args){
 var mode=args[0];var service=new ProcessService("/bin/sleep",mode=="delayed"?"1":"20","/",false,false,null,null);
 await service.StartAsync();
 var tracked=Process.Owned.Single();
 try{
  Need(!tracked.HasExited,"fixture child exited before test");
  if(mode=="delayed")Process.Mode="noop";
  if(mode=="denied")Process.Mode="denied";
  if(mode=="sibling"){
   var sibling=new ProcessService("/bin/sleep","20","/",false,false,null,null);await sibling.StartAsync();
  }
  var elapsed=Stopwatch.StartNew();Exception? failure=null;
  try{await service.StopAsync();}catch(Exception e){failure=e;}
  if(mode=="denied"){
   Need(failure!=null,"Kill failure falsely returned success while child remained alive");
   Need(!tracked.HasExited,"denied fixture must remain alive until owned cleanup");
   Need(elapsed.Elapsed<TimeSpan.FromSeconds(8),"Stop was not bounded");
  }else{
   Need(failure==null,"Expected confirmed stop, got "+failure?.GetType().Name);
   Need(tracked.HasExited,"Stop returned before actual tracked child exited");
   if(mode=="sibling")Need(!Process.Owned[1].HasExited,"Unrelated fixture sibling was killed");
   await service.StopAsync(); // confirmed repeated stop must remain harmless
  }
 }finally{foreach(var p in Process.Owned)await p.Cleanup();}
 Console.WriteLine("PASS "+mode);
 }
}
}
'''
class ProcessStopTests(unittest.TestCase):
 @classmethod
 def setUpClass(cls):
  cls.temp=tempfile.TemporaryDirectory(prefix='ter-process-stop-');cls.addClassCleanup(cls.temp.cleanup);folder=Path(cls.temp.name)
  target=folder/'ServiceLib/Services/ProcessService.cs';target.parent.mkdir(parents=True);target.write_text((ROOT/'termitus/tools/fixtures/ProcessService.upstream.cs').read_text())
  script=(ROOT/'apply-changes.sh').read_text();begin='# BEGIN TER PROCESS STOP\n';end='# END TER PROCESS STOP'
  if begin in script:
   block=script.split(begin,1)[1].split(end,1)[0];prelude='set -euo pipefail\nROOT="$1"\nbackup(){ [ -f "$1.bak" ] || cp "$1" "$1.bak"; }\n'
   for _ in range(2):
    p=subprocess.run(['/bin/bash','-c',prelude+block,'patch',str(folder)],capture_output=True,text=True,timeout=10)
    if p.returncode:raise AssertionError(p.stdout+p.stderr)
  actual=target.read_text().replace('namespace ServiceLib.Services;','')
  host=Path(shutil.which('dotnet') or Path.home()/'.dotnet/dotnet').resolve();cls.host=host
  version=lambda p:tuple(int(n) for n in p.name.split('.') if n.isdigit())
  sdk=max((host.parent/'sdk').iterdir(),key=version);refs=max((host.parent/'packs/Microsoft.NETCore.App.Ref').iterdir(),key=version)/'ref/net10.0';runtime=max((host.parent/'shared/Microsoft.NETCore.App').iterdir(),key=version).name
  cs=folder/'Proof.cs';cs.write_text(FIXTURE.replace('// ACTUAL_CLASS',actual));cls.dll=folder/'Proof.dll'
  p=subprocess.run([str(host),'exec',str(sdk/'Roslyn/bincore/csc.dll'),'-nologo','-t:exe','-out:'+str(cls.dll),*['-r:'+str(p) for p in refs.glob('*.dll')],str(cs)],capture_output=True,text=True,timeout=30)
  if p.returncode:raise AssertionError(p.stdout+p.stderr)
  cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net10.0','framework':{'name':'Microsoft.NETCore.App','version':runtime}}}))
 def check(self,scenario):
  run=subprocess.run([str(self.host),str(self.dll),scenario],capture_output=True,text=True,timeout=12);self.assertEqual(run.returncode,0,run.stdout+run.stderr)
 def test_noop_signal_waits_for_actual_owned_exit(self):self.check('delayed')
 def test_denied_signal_cannot_claim_success(self):self.check('denied')
 def test_actual_owned_child_is_stopped_and_repeat_is_safe(self):self.check('normal')
 def test_unrelated_owned_fixture_sibling_is_not_targeted(self):self.check('sibling')
if __name__=='__main__':unittest.main()
