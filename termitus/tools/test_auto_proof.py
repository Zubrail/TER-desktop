"""Compile actual receipt method + snapshot with adversarial local data; no app/network/restore."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
ROOT=Path(__file__).resolve().parents[2]
FIXTURE=r'''
using System;using System.Threading;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace ServiceLib.Services {
public static class TermitusAutoPressure {
 public sealed record Profile(string IndexId,string Group,string? Key);
 public sealed record Feed(string Group,string Url);
 public static string? ProfileKey(P p)=>p.Key;
}
public class P {public string IndexId="secret-id",Subid="secret-group",Key="secret-wire-key";}
class F {public string Id="secret-group",Url="https://secret.example/sub/token";public bool Enabled=true;}
class AppManager {
 public static AppManager Instance=new();public List<P> Profiles=[new()];public List<F> Feeds=[new()];
 public TaskCompletionSource? HoldProfiles,HoldFeeds;public bool FailRead;public int Reads;
 public async Task<List<P>> ProfileItems(string unused){Reads++;if(FailRead)throw new Exception("https://secret.example/sub/token");if(HoldProfiles!=null)await HoldProfiles.Task;return Profiles;}
 public async Task<List<F>> SubItems(){if(HoldFeeds!=null)await HoldFeeds.Task;return Feeds;}
}
static class Logging {public static bool Fail;public static List<string> Lines=[];public static TaskCompletionSource Done=new(TaskCreationOptions.RunContinuationsAsynchronously);public static void SaveLog(string line){if(Fail)throw new Exception("secret log failure");Lines.Add(line);Done.TrySetResult();}}
static class TermitusLocations {public const string AutoKey="auto";}
// ACTUAL_SNAPSHOT
class Proof {
 TermitusCorePreferenceSnapshot? _corePreference;
 string _choice="auto";
 // ACTUAL_HOOK
 // ACTUAL_METHOD
 static void Need(bool b,string text){if(!b)throw new Exception(text);}
 static async Task Main(string[] args){
 var mode=args[0];var p=new Proof();var db=AppManager.Instance;
 var now=DateTimeOffset.UtcNow;
 var profiles=db.Profiles.Select(x=>new TermitusAutoPressure.Profile(x.IndexId,x.Subid,x.Key)).ToList();
 var feeds=db.Feeds.Select(x=>new TermitusAutoPressure.Feed(x.Id,x.Url)).ToList();
 p._corePreference=new(profiles,feeds,new HashSet<string>{"secret-id"}, mode=="stale"?now.AddSeconds(-1):now.AddMinutes(2),mode=="clockrollback"?now.AddMinutes(1):now.AddSeconds(-1));
 var accepted=p._corePreference;bool owns=true;
 if(mode=="manual")p._choice="manual-country";
 if(mode=="error")db.FailRead=true;
 if(mode=="log-error")Logging.Fail=true;
 if(mode=="binding")db.Profiles[0].Key="changed-wire";
 if(mode=="feed")db.Feeds[0].Url="https://changed.example/newtoken";
 if(mode=="late-profile" || mode=="late-manual" || mode=="nonblocking")db.HoldProfiles=new(TaskCreationOptions.RunContinuationsAsynchronously);
 if(mode=="late-feed")db.HoldFeeds=new(TaskCreationOptions.RunContinuationsAsynchronously);
 if(mode=="nonblocking"){
   p.StartPreferredConnectProof(accepted,"secret-id",()=>owns);
   p.StartPreferredConnectProof(accepted,"secret-id",()=>owns);
   Need(db.Reads==1,"Duplicate pending reads accumulated");
   Need(Logging.Lines.Count==0,"Receipt read was not held");
   // This line is reached while the DB reply remains incomplete: actual hook returns void.
   Need(!db.HoldProfiles!.Task.IsCompleted,"DB was completed before hook returned");
   db.HoldProfiles.SetResult();await Logging.Done.Task.WaitAsync(TimeSpan.FromSeconds(5));
   Need(Logging.Lines.Count==1,"Detached receipt did not finish");return;
 }
 var run=p.RecordPreferredConnectAsync(accepted,mode=="fallback"?"other-id":"secret-id",()=>owns);
 if(mode=="late-manual"){p._choice="manual-country";db.HoldProfiles!.SetResult();}
 if(mode=="late-profile"){owns=false;db.HoldProfiles!.SetResult();}
 if(mode=="late-feed"){p._corePreference=new(profiles,feeds,new HashSet<string>{"secret-id"},now.AddMinutes(2));db.HoldFeeds!.SetResult();}
 await run;
 if(mode=="valid")Need(Logging.Lines.SequenceEqual(new[]{"TER Auto proof v1: selected_preferred=true; hint_fresh=true; binding_current=true; startup_confirmed=true"}),"Missing fixed proof");
 else if(mode=="error")Need(Logging.Lines.SequenceEqual(new[]{"TER Auto proof v1: unavailable"}),"Failure must not claim proof or log exception body");
 else Need(Logging.Lines.Count==0,"Invalid operation produced proof");
 Need(!string.Join("",Logging.Lines).Contains("secret"),"PII leaked");
 Console.WriteLine("PASS");
 }
}
}
'''
class AutoProofTests(unittest.TestCase):
 @classmethod
 def setUpClass(cls):
  source=(ROOT/'termitus/overlay/ServiceLib/ViewModels/TermitusHomeViewModel.AutoPressure.cs').read_text()
  start=source.index('    private async Task RecordPreferredConnectAsync(')
  end=source.index('    private async Task<IReadOnlySet<string>>',start)
  method=source[start:end]
  hook=source[source.index('    private int _preferredProofRunning;'):source.index('    /// <summary>Fixed, local diagnostic')]
  snapshot=(ROOT/'termitus/overlay/ServiceLib/Services/TermitusCorePreferenceSnapshot.cs').read_text().replace('namespace ServiceLib.Services;','')
  host=Path(shutil.which('dotnet') or Path.home()/'.dotnet/dotnet').resolve();cls.host=host
  version=lambda p:tuple(int(n) for n in p.name.split('.') if n.isdigit())
  sdk=max((host.parent/'sdk').iterdir(),key=version);refs=max((host.parent/'packs/Microsoft.NETCore.App.Ref').iterdir(),key=version)/'ref/net10.0'
  runtime=max((host.parent/'shared/Microsoft.NETCore.App').iterdir(),key=version).name
  cls.temp=tempfile.TemporaryDirectory(prefix='ter-auto-proof-');cls.addClassCleanup(cls.temp.cleanup);folder=Path(cls.temp.name)
  cs=folder/'Proof.cs';cs.write_text(FIXTURE.replace('// ACTUAL_METHOD',method).replace('// ACTUAL_HOOK',hook).replace('// ACTUAL_SNAPSHOT',snapshot));cls.dll=folder/'Proof.dll'
  run=subprocess.run([str(host),'exec',str(sdk/'Roslyn/bincore/csc.dll'),'-nologo','-t:exe','-out:'+str(cls.dll),*['-r:'+str(p) for p in refs.glob('*.dll')],str(cs)],capture_output=True,text=True,timeout=30)
  if run.returncode:raise AssertionError(run.stdout+run.stderr)
  cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net10.0','framework':{'name':'Microsoft.NETCore.App','version':runtime}}}))
 def check(self,mode):
  run=subprocess.run([str(self.host),str(self.dll),mode],capture_output=True,text=True,timeout=5);self.assertEqual(run.returncode,0,run.stdout+run.stderr)
 def test_actual_hook_returns_before_held_db_reply(self):self.check('nonblocking')
 def test_late_manual_choice_has_no_proof(self):self.check('late-manual')
 def test_valid_bound_preferred_has_only_fixed_fields(self):self.check('valid')
 def test_logging_failure_does_not_escape_diagnostic(self):self.check('log-error')
 def test_read_error_is_fixed_unknown_without_exception_body(self):self.check('error')
 def test_expired_hint_has_no_proof(self):self.check('stale')
 def test_clock_rollback_has_no_proof(self):self.check('clockrollback')
 def test_manual_choice_has_no_proof(self):self.check('manual')
 def test_replaced_profile_has_no_proof(self):self.check('binding')
 def test_replaced_feed_has_no_proof(self):self.check('feed')
 def test_fallback_has_no_preferred_proof(self):self.check('fallback')
 def test_late_profile_reply_has_no_proof(self):self.check('late-profile')
 def test_replaced_snapshot_during_feed_read_has_no_proof(self):self.check('late-feed')
 def test_real_connect_wiring_keeps_generation_and_policy_checks(self):
  s=(ROOT/'termitus/overlay/ServiceLib/ViewModels/TermitusHomeViewModel.cs').read_text()
  self.assertIn('() => confirmedRun = core.TermitusCoreRunFor(startedId)',s)
  self.assertIn('if (acceptedPreference != null && confirmedRun is { } run)',s)
  start=s.index('        StartPreferredConnectProof(')
  self.assertGreater(start,s.index('        SetBusy(false);',s.index('var startupConfirmed')))
  self.assertNotIn('await RecordPreferredConnectAsync',s)
  self.assertIn('() => _connected && !_busy',s)
  self.assertIn('&& core.TermitusCoreRunMatches(startedId, run)',s)
  self.assertNotIn('currentRun))) return;',s)
if __name__=='__main__':unittest.main()
