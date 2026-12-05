"""Run isolated cleanup phase checks with an explicitly selected official PowerShell."""
import argparse,hashlib,json,os,pathlib,subprocess,tempfile
p=argparse.ArgumentParser()
p.add_argument('--pwsh',required=True)
a=p.parse_args()
legacy=pathlib.Path(__file__).parent.parent.joinpath('termitus/overlay/ServiceLib/Services/TermitusWinProcessIdentity.cs').read_text(encoding='utf-8')
source=pathlib.Path(__file__).with_name('cleanup-previous.ps1').read_text(encoding='utf-8').replace('@LEGACY_PROCESS_SOURCE@', legacy)
pwsh=a.pwsh
for case in ['owned','unknown','unknown_directory','modified','reparse','bad_manifest','validation_only','validation_reparse','validation_modified','validation_unknown']:
 with tempfile.TemporaryDirectory(prefix='ter-cleanup-fixture-') as td:
  base=pathlib.Path(td).resolve(); root=base/'Programs'/'TER.previous';root.mkdir(parents=True)
  owned=root/'TER.exe';owned.write_bytes(b'SYNTHETIC NEVER RUN')
  m=json.dumps({'files':[{'path':'TER.exe','sha256':hashlib.sha256(owned.read_bytes()).hexdigest()}]},separators=(',',':'),sort_keys=True)
  (root/'ter-owned-files.json').write_text(m, encoding='utf-8')
  approved=hashlib.sha256(m.encode()).hexdigest()
  if case=='unknown_directory':(root/'customer').mkdir()
  if case=='bad_manifest':(root/'ter-owned-files.json').write_text('{}', encoding='utf-8')
  if case in ['validation_only','validation_reparse','validation_modified','validation_unknown']:
   current=base/'Programs'/'TER';current.mkdir()
   (current/'TER.exe').write_bytes(owned.read_bytes())
   (current/'ter-owned-files.json').write_text(m, encoding='utf-8')
  if case=='validation_modified':(current/'TER.exe').write_text('changed', encoding='utf-8')
  if case=='validation_unknown':(current/'customer.txt').write_text('keep', encoding='utf-8')
  if case=='validation_reparse':
   (current/'link').symlink_to(base/'elsewhere')
  if case=='unknown':(root/'customer.txt').write_text('keep', encoding='utf-8')
  if case=='modified':owned.write_text('changed', encoding='utf-8')
  if case=='reparse':(root/'link').symlink_to(base/'elsewhere')
  script=base/'cleanup.ps1';script.write_text(source.replace('@APPROVED_HASHES@',"'"+approved+"'"), encoding='utf-8')
  env=dict(os.environ,LOCALAPPDATA=str(base))
  if case in ['validation_only','validation_reparse','validation_modified','validation_unknown']:env['TER_INSTALLER_VALIDATE_ONLY']='1'
  r=subprocess.run([pwsh,'-NoLogo','-NoProfile','-NonInteractive','-File',str(script)],env=env,capture_output=True,text=True)
  print(case,r.returncode,r.stdout.strip(),r.stderr.strip())
  if case=='owned':assert r.returncode==0 and not root.exists()
  elif case=='validation_only':assert r.returncode==0 and owned.exists() and (current/'TER.exe').exists()
  else:assert r.returncode!=0 and owned.exists() and (root/'ter-owned-files.json').exists()
print('Ten real PowerShell fixture phase checks passed (host OS, not native Windows acceptance)')
# Force only the compiler branch with invalid synthetic source. Its failure must
# remain fail-closed and must not expose compiler source/context through nsExec.
with tempfile.TemporaryDirectory(prefix='ter-compiler-error-') as td:
 base=pathlib.Path(td).resolve(); keep=base/'keep.txt';keep.write_text('keep', encoding='utf-8')
 failure=pathlib.Path(__file__).with_name('cleanup-previous.ps1').read_text(encoding='utf-8').replace(
  "if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT)", 'if ($true)').replace(
  '@LEGACY_PROCESS_SOURCE@', '// SYNTHETIC_COMPILER_CONTEXT_MUST_NOT_LEAK\ninvalid C#').replace('@APPROVED_HASHES@', "'synthetic-never-used'")
 script=base/'failure.ps1';script.write_text(failure, encoding='utf-8')
 r=subprocess.run([pwsh,'-NoLogo','-NoProfile','-NonInteractive','-File',str(script)],env=dict(os.environ,LOCALAPPDATA=str(base)),capture_output=True,text=True)
 assert r.returncode==1 and r.stdout.strip()=='TER_PREFLIGHT_COMPILER_FAILED' and not r.stderr.strip(), (r.returncode,r.stdout,r.stderr)
 assert keep.read_text(encoding='utf-8')=='keep'
 print('Compiler failure is sanitized and fail-closed before file mutation')
