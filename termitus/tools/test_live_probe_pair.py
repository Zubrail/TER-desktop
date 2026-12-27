"""Actual shared/live probe code, local compiler and synthetic loopback only."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SERVICES = ROOT / 'termitus/overlay/ServiceLib/Services'
HEADER = r'''
global using System; global using System.Linq; global using System.Text;
global using System.Net; global using System.Net.Http; global using System.Net.Sockets;
global using System.Threading; global using System.Threading.Tasks; global using System.Diagnostics;
namespace ServiceLib.Services {
 static class Global { public static TimeSpan LocalFetch=TimeSpan.FromMilliseconds(450);
 public static string[] SpeedPingTestUrls={"https://www.gstatic.com/generate_204"}; }
 static class TextExt {public static bool IsNullOrEmpty(this string? s)=>string.IsNullOrEmpty(s);}
 static class Logging {public static void SaveLog(string s){}}
 static class TermitusLocalGuard {public static WebProxy Proxy(int port)=>new("http://127.0.0.1:"+port);}
}
'''
# Existing production API is deliberately used without requiring the new result type.
# Parent compiles, then fails on actual one-HEAD behavior rather than missing symbols.
FIXTURE = r'''
using ServiceLib.Services;
class Proof {
 static void Need(bool b,string why){if(!b)throw new Exception(why);}
 static async Task Main(string[] args){
 if(args[0]=="locale"){
   var label=new Labels();Need(label.StatPing.Contains("Повторный"),"RU repeat label");
   Need(label.FirstProbe(670,1,1).Contains("670")&&label.FirstProbe(670,1,1).Contains("1/1"),"RU first/count retained");
   label.English=true;Need(label.StatPing=="Repeat latency","EN repeat label");
   Need(label.FirstProbe(-1,1,2).Contains("—")&&label.FirstProbe(-1,1,2).Contains("1/2"),"Unknown is not invented warm sample");
 }else if(args[0]=="http"){
   using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
   int port=((IPEndPoint)listener.LocalEndpoint).Port, calls=0, connections=0;
   var methods=new System.Collections.Generic.List<string>();
   using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(4));
   var server=Task.Run(async()=>{
     try{
       while(calls<2){using var socket=await listener.AcceptTcpClientAsync(stop.Token);connections++;
         using var stream=socket.GetStream();using var reader=new System.IO.StreamReader(stream,leaveOpen:true);
         while(calls<2){var line=await reader.ReadLineAsync(stop.Token);if(line==null)break;
           methods.Add(line.Split(' ')[0]);while(!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))){}
           calls++;await Task.Delay(calls==1?70:2,stop.Token);
           await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: keep-alive\r\n\r\n"),stop.Token);
         }
       }
     }catch(OperationCanceledException){}
   });
   object result=await TermitusLive.PingThroughTunnelAsync(port,"http://fixture.invalid/probe",CancellationToken.None);
   stop.Cancel();await server;
   Need(calls==2&&methods.All(x=>x=="GET"),"Expected two GET samples; actual "+string.Join(",",methods));
   Need(connections==1,"Pair must reuse one client connection when server permits");
   var type=result.GetType();int Value(string key)=>(int)type.GetProperty(key)!.GetValue(result)!;
   Need(Value("FirstMs")>0&&Value("RepeatMs")>0&&Value("Attempts")==2,"Both samples retained");
   Need(Value("BestMs")==Math.Min(Value("FirstMs"),Value("RepeatMs")),"Best is not always repeat");
 }else{

   var target=new Uri("https://www.gstatic.com/generate_204");
   if(args[0]=="ordering"){
     var firstBest=new TermitusPingPair(12,65,2);
     Need(firstBest.RepeatMs==65&&firstBest.BestMs==12,"Repeat must not be relabelled minimum");
     var coldSlow=new TermitusPingPair(670,93,2);
     Need(coldSlow.FirstMs==670&&coldSlow.ClassificationMs==670,"Cold sample must not disappear or turn green");
     var partial=new TermitusPingPair(670,-1,1);
     Need(partial.Successful==1&&partial.Attempts==1&&partial.RepeatMs==-1&&partial.ClassificationMs==0,"Partial is not warm success");
   }else if(args[0]=="deadline"){
     int calls=0;var elapsed=Stopwatch.StartNew();
     var pair=await TermitusRealPing.SamplePairAsync(target,async(_,ct)=>{
       if(++calls==1)return new HttpResponseMessage(HttpStatusCode.NoContent);
       await Task.Delay(Timeout.Infinite,ct);return new HttpResponseMessage(HttpStatusCode.NoContent);
     },budget:TimeSpan.FromMilliseconds(170));
     Need(pair.FirstMs>0&&pair.RepeatMs==-1&&pair.Successful==1&&pair.Attempts==2,"Deadline lost first or invented repeat");
     Need(elapsed.Elapsed<TimeSpan.FromSeconds(2),"Shared budget was applied twice");
   }else if(args[0]=="late"){
     var pair=await TermitusRealPing.SamplePairAsync(target,async(_,ct)=>{
       var expired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
       using var reg=ct.Register(()=>expired.TrySetResult());await expired.Task;
       return new HttpResponseMessage(HttpStatusCode.NoContent);
     },budget:TimeSpan.FromMilliseconds(25));
     Need(pair.FirstMs==-1&&pair.RepeatMs==-1&&pair.Successful==0,"Late response accepted");
   }else if(args[0]=="cancel"){
     int calls=0;using var cancel=new CancellationTokenSource();bool cancelled=false;
     try{await TermitusRealPing.SamplePairAsync(target,(_,ct)=>{
       if(++calls==2){cancel.Cancel();ct.ThrowIfCancellationRequested();}
       return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
     },cancel.Token);}catch(OperationCanceledException){cancelled=true;}
     Need(cancelled&&calls==2,"Caller cancellation returned partial success");
   }else if(args[0]=="status-dispose"){
     var responses=new System.Collections.Generic.List<HttpResponseMessage>();
     var pair=await TermitusRealPing.SamplePairAsync(target,(_,ct)=>{
       var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("synthetic")};
       responses.Add(response);return Task.FromResult(response);
     });
     Need(pair.Successful==0&&pair.BestMs==-1&&pair.Attempts==2,"Built-in204 accepted other2xx");
     foreach(var response in responses){bool disposed=false;try{await response.Content.ReadAsStringAsync();}catch(ObjectDisposedException){disposed=true;}Need(disposed,"Response not disposed");}
   }else if(args[0]=="legacy-best"){
     int calls=0;
     int result=await TermitusRealPing.SampleAsync(target,async(_,ct)=>{
       await Task.Delay(++calls==1?70:2,ct);return new HttpResponseMessage(HttpStatusCode.NoContent);
     });
     Need(result>0&&calls==2,"Legacy profile API no longer returns an eligible best");
   }else if(args[0]=="zero-port"){
     var pair=await TermitusLive.PingThroughTunnelAsync(0,"http://fixture.invalid",CancellationToken.None);
     Need(pair.Attempts==0&&pair.Successful==0&&pair.RepeatMs==-1,"No endpoint fabricated a sample");
   }

 }
 Console.WriteLine("PASS "+args[0]);
 }
}
'''


class LiveProbePairTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(prefix='ter-live-pair-')
        cls.addClassCleanup(cls.tmp.cleanup)
        folder = Path(cls.tmp.name)
        cls.host = Path(shutil.which('dotnet') or Path.home() / '.dotnet/dotnet').resolve()
        base = cls.host.parent
        version = lambda p: tuple(int(n) for n in p.name.split('.') if n.isdigit())
        sdk = max((base / 'sdk').iterdir(), key=version)
        refs = max((base / 'packs/Microsoft.NETCore.App.Ref').iterdir(), key=version) / 'ref/net10.0'
        runtime = max((base / 'shared/Microsoft.NETCore.App').iterdir(), key=version).name
        header = folder / 'Globals.cs'; header.write_text(HEADER)
        fixture = folder / 'Proof.cs'; fixture.write_text(FIXTURE)
        locale = (SERVICES / 'TermitusLocale.cs').read_text().splitlines()
        members = [line for line in locale if any('public string ' + name in line
                   for name in ('StatPing =>', 'FirstProbe(', 'TipStatPing =>'))]
        if len(members) != 3:
            raise AssertionError('Expected exact actual paired-probe locale members')
        labels = folder / 'Labels.cs'
        labels.write_text('class Labels { public bool English; string S(string ru,string en)=>English?en:ru; '
                          'string Ms(int value)=>value.ToString();\n' + '\n'.join(members) + '\n}')
        cls.dll = folder / 'Proof.dll'
        run = subprocess.run([str(cls.host), 'exec', str(sdk / 'Roslyn/bincore/csc.dll'), '-nologo', '-nullable:enable',
            '-t:exe', '-out:' + str(cls.dll), *['-r:' + str(p) for p in refs.glob('*.dll')], str(header),
            str(SERVICES / 'TermitusLive.cs'), str(SERVICES / 'TermitusRealPing.cs'), str(fixture), str(labels)],
            capture_output=True, text=True, timeout=30)
        if run.returncode:
            raise AssertionError(run.stdout + run.stderr)
        cls.dll.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions': {
            'tfm': 'net10.0', 'framework': {'name': 'Microsoft.NETCore.App', 'version': runtime}}}))

    def check(self, scenario):
        run = subprocess.run([str(self.host), str(self.dll), scenario], capture_output=True, text=True, timeout=10)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)

    def test_live_uses_two_get_samples_and_one_client(self): self.check('http')
    def test_first_repeat_and_best_are_distinct(self): self.check('ordering')
    def test_one_deadline_keeps_first_without_fabricated_repeat(self): self.check('deadline')
    def test_late_response_is_not_success(self): self.check('late')
    def test_caller_cancellation_never_returns_partial_success(self): self.check('cancel')
    def test_strict_status_and_response_disposal(self): self.check('status-dispose')
    def test_profile_best_api_stays_compatible(self): self.check('legacy-best')
    def test_no_endpoint_means_no_samples(self): self.check('zero-port')
    def test_actual_russian_english_labels_keep_first_count_and_unknown(self): self.check('locale')


if __name__ == '__main__':
    unittest.main()
