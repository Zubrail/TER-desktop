"""Compile the actual RetestAsync body against a delayed synthetic UI queue.

Uses installed .NET SDK reference assemblies directly: no application launch,
NuGet restore, core, profiles, credentials, network or release build.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / 'termitus/overlay/ServiceLib/ViewModels/TermitusHomeViewModel.cs'
FIXTURE = r'''
using System; using System.Collections.Concurrent; using System.Threading; using System.Threading.Tasks;
class Proof {
 bool _busy=false, IsTesting=false, IsServerRefreshing=false, _connected=true;
 int _retestRunning=0, calls=0, selections=0;
 readonly ConcurrentQueue<Action> ui=new();
 TaskCompletionSource release=new(TaskCreationOptions.RunContinuationsAsynchronously);
 TaskCompletionSource cleanup=new(TaskCreationOptions.RunContinuationsAsynchronously);
 TaskCompletionSource cleanupEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
 bool failProbe=false, holdCleanup=false, failCleanup=false;
 void InvalidateAutoHealth(){}
 void OnUi(Action action)=>ui.Enqueue(action);
 void FlushUi(){while(ui.TryDequeue(out var action))action();}
 Task TestAllAsync(){calls++;return failProbe?Task.FromException(new InvalidOperationException("synthetic")):release.Task;}
 Task ApplyChoiceAsync(){selections++;return Task.CompletedTask;}
 Task ApplyIdleAutoPressureAsync()=>Task.CompletedTask;
 Task BuildRowsAsync(){if(failCleanup)return Task.FromException(new InvalidOperationException("synthetic cleanup"));if(holdCleanup){cleanupEntered.TrySetResult();return cleanup.Task;}return Task.CompletedTask;}
 Task RefreshStateAsync()=>Task.CompletedTask;
 // ACTUAL_METHOD
 static void Need(bool condition,string why){if(!condition)throw new Exception(why);}
 static async Task Main(string[] args){
 var p=new Proof();
 if(args[0]=="queued-ui"){
   var a=p.RetestAsync();var b=p.RetestAsync();
   Need(p.calls==1,"Duplicate full retest queued before UI dispatch");
   p.release.SetResult();await Task.WhenAll(a,b);p.FlushUi();
   Need(p.selections==0,"Connected session must not be reselected");
   p.release=new(TaskCreationOptions.RunContinuationsAsynchronously);
   var c=p.RetestAsync();Need(p.calls==2,"Later explicit retest must remain available");
   p.release.SetResult();await c;
 }else if(args[0]=="cleanup-inflight"){
   p.holdCleanup=true;var a=p.RetestAsync();p.release.SetResult();
   await p.cleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
   p.FlushUi();var b=p.RetestAsync();Need(p.calls==1,"Retest reentered during pending cleanup");
   p.cleanup.SetResult();await Task.WhenAll(a,b);
 }else{
   p.failProbe=args[0]=="probe-failure";p.failCleanup=args[0]=="cleanup-failure";
   p.release.SetResult();try{await p.RetestAsync();}catch(InvalidOperationException){}
   p.FlushUi();p.failProbe=p.failCleanup=false;
   p._connected=false;await p.RetestAsync();
   Need(p.calls==2,"Failure left retest permanently held");
   Need(p.selections==1,"Idle successful retest must retain ordinary selection");
 }
 Console.WriteLine("PASS "+args[0]);
 }
}
'''


class RetestGateTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        source = SOURCE.read_text()
        start = source.index('    private async Task RetestAsync()')
        end = source.index('    private async Task SelectLocationAsync', start)
        method = source[start:end].strip()
        host = Path(shutil.which('dotnet') or Path.home() / '.dotnet/dotnet').resolve()
        cls.host = host
        base = host.parent
        version = lambda p: tuple(int(n) for n in p.name.split('.') if n.isdigit())
        sdk = max((base / 'sdk').iterdir(), key=version)
        refs = max((base / 'packs/Microsoft.NETCore.App.Ref').iterdir(), key=version) / 'ref/net10.0'
        runtime = max((base / 'shared/Microsoft.NETCore.App').iterdir(), key=version).name
        cls.temp = tempfile.TemporaryDirectory(prefix='ter-retest-gate-')
        cls.addClassCleanup(cls.temp.cleanup)
        folder = Path(cls.temp.name)
        cs = folder / 'Proof.cs'
        cs.write_text(FIXTURE.replace('// ACTUAL_METHOD', method))
        cls.dll = folder / 'Proof.dll'
        args = [str(host), 'exec', str(sdk / 'Roslyn/bincore/csc.dll'), '-nologo', '-t:exe',
                '-out:' + str(cls.dll), *['-r:' + str(p) for p in refs.glob('*.dll')], str(cs)]
        compiled = subprocess.run(args, capture_output=True, text=True, timeout=30)
        if compiled.returncode:
            raise AssertionError(compiled.stdout + compiled.stderr)
        cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({
            'runtimeOptions': {'tfm': 'net10.0', 'framework': {'name': 'Microsoft.NETCore.App', 'version': runtime}}}))

    def check(self, scenario):
        run = subprocess.run([str(self.host), str(self.dll), scenario], capture_output=True, text=True, timeout=10)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)

    def test_duplicates_before_ui_dispatch_are_not_queued(self): self.check('queued-ui')
    def test_guard_covers_asynchronous_cleanup(self): self.check('cleanup-inflight')
    def test_probe_failure_allows_next_explicit_attempt(self): self.check('probe-failure')
    def test_cleanup_failure_allows_next_explicit_attempt(self): self.check('cleanup-failure')


if __name__ == '__main__':
    unittest.main()
