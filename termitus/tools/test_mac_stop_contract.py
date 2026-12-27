"""Actual Mac adapter methods; only readonly kill(pid,0) on fixture-owned child.
Missing/changed markers or an uncertain native identity never authorize a halt.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from test_quit_contract import method, UP
FIXTURE=r'''
using System;using System.IO;using System.Diagnostics;using System.Runtime.InteropServices;using System.Threading;using System.Threading.Tasks;
static class Utils {public static bool IsNonWindows()=>!OperatingSystem.IsWindows();}
static class Logging {public static void SaveLog(string s){}public static void SaveLog(string s,Exception e){}}
static class TermitusMacCore {
 static readonly SemaphoreSlim Gate=new(1,1);const string Tag="fixture";
 public static string Folder=Path.Combine(Path.GetTempPath(),"ter-mac-stop-"+Guid.NewGuid().ToString("N"));
 public static string PidFile=>Path.Combine(Folder,"pid");public static string HaltFile=>Path.Combine(Folder,"halt");
 public static int CurrentPid=-1;public static bool UnknownApi;
 public static int ReadPid()=>CurrentPid;static bool SupervisorAlive()=>true;
 static void TryDelete(string path){if(File.Exists(path))File.Delete(path);}
 [DllImport("libc",EntryPoint="kill",SetLastError=true)]static extern int NativeKill(int pid,int sig);
 static int LibcKill(int pid,int sig){if(UnknownApi){Marshal.SetLastPInvokeError(13);return -1;}return NativeKill(pid,sig);}
 // PID_ALIVE
 // PID_EXIT
 // ROOT_STOP
}
class Adapter {
 readonly int _pid;readonly CancellationTokenSource _cts=new();public Adapter(int pid){_pid=pid;}
 // HAS_EXITED
 // ADAPTER_STOP
}
class Proof {
 static void Need(bool b,string text){if(!b)throw new Exception(text);}
 static async Task Main(string[] args){
 Directory.CreateDirectory(TermitusMacCore.Folder);
 using var owned=Process.Start(new ProcessStartInfo("/bin/sleep"){ArgumentList={"20"},UseShellExecute=false})!;
 try {
  var mode=args[0];var adapter=new Adapter(mode=="unknown-pid"?0:owned.Id);
  TermitusMacCore.CurrentPid=mode=="changed-binding"?-1:owned.Id;
  if(mode=="uncertain-api")TermitusMacCore.UnknownApi=true;
  if(mode=="gone"){owned.Kill();await owned.WaitForExitAsync();Need(adapter.HasExited,"Actual gone child not confirmed");await adapter.StopAsync();}
  else {
   Need(!adapter.HasExited,"Missing marker/uncertain identity falsely confirmed exit");
   Exception? failure=null;try{await adapter.StopAsync();}catch(Exception e){failure=e;}
   Need(failure!=null,"Adapter stop falsely succeeded");Need(!owned.HasExited,"Adapter signalled fixture child directly");
  }
  Need(!File.Exists(TermitusMacCore.HaltFile),"Unknown/replaced/missing marker authorized halt");
 }finally{if(!owned.HasExited)owned.Kill();await owned.WaitForExitAsync();Directory.Delete(TermitusMacCore.Folder,true);}
 Console.WriteLine("PASS");
 }
}
'''
class MacStopContractTests(unittest.TestCase):
 @classmethod
 def setUpClass(cls):
  file='ServiceLib/Services/TermitusMacCore.cs';source=(UP/file).read_text();code=FIXTURE
  for key,signature in [('PID_ALIVE','    public static bool PidAlive('),('PID_EXIT','    public static bool PidExitConfirmed('),('ROOT_STOP','    public static async Task StopAsync(int? expectedPid'),('ADAPTER_STOP','    public override async Task StopAsync()')]:
   text=method(file,signature).replace('public override async Task','public async Task');code=code.replace('// '+key,text)
  line=next(x for x in source.splitlines() if 'public override bool HasExited =>' in x).replace('public override bool','public bool');code=code.replace('// HAS_EXITED',line)
  host=Path(shutil.which('dotnet') or Path.home()/'.dotnet/dotnet').resolve();cls.host=host;version=lambda p:tuple(int(n) for n in p.name.split('.') if n.isdigit());sdk=max((host.parent/'sdk').iterdir(),key=version);refs=max((host.parent/'packs/Microsoft.NETCore.App.Ref').iterdir(),key=version)/'ref/net10.0';runtime=max((host.parent/'shared/Microsoft.NETCore.App').iterdir(),key=version).name
  cls.temp=tempfile.TemporaryDirectory(prefix='ter-mac-stop-contract-');cls.addClassCleanup(cls.temp.cleanup);folder=Path(cls.temp.name);cs=folder/'Proof.cs';cs.write_text(code);cls.dll=folder/'Proof.dll';run=subprocess.run([str(host),'exec',str(sdk/'Roslyn/bincore/csc.dll'),'-nologo','-t:exe','-out:'+str(cls.dll),*['-r:'+str(p) for p in refs.glob('*.dll')],str(cs)],capture_output=True,text=True,timeout=30)
  if run.returncode:raise AssertionError(run.stdout+run.stderr)
  cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net10.0','framework':{'name':'Microsoft.NETCore.App','version':runtime}}}))
 def check(self,scenario):
  run=subprocess.run([str(self.host),str(self.dll),scenario],capture_output=True,text=True,timeout=7);self.assertEqual(run.returncode,0,run.stdout+run.stderr)
 def test_removed_pid_marker_with_live_owned_child_is_not_exit(self):self.check('missing-marker')
 def test_changed_marker_binding_refuses_halt(self):self.check('changed-binding')
 def test_unknown_prebound_pid_refuses_halt(self):self.check('unknown-pid')
 def test_uncertain_native_api_is_not_exit(self):self.check('uncertain-api')
 def test_confirmed_gone_child_needs_no_privileged_halt(self):self.check('gone')
if __name__=='__main__':unittest.main()
