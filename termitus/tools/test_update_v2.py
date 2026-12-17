"""Pure signing/compatibility and pre-publish lessons refusal; existing public fixture seed only."""
import base64,importlib.util,json,subprocess,tempfile,unittest,os
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
spec=importlib.util.spec_from_file_location('signer',ROOT/'termitus/tools/sign_release.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
class UpdateV2Tests(unittest.TestCase):
 def test_dual_signatures_domain_and_tamper(self):
  seed=bytes(range(32));pk=m.public_key(seed);u={'win_x64':'https://example.test/TER-0.8.2.zip'};h={'win_x64':'ab'*32}
  old=m.canonical('0.8.2','notes',u,h);v2=m.canonical_v2('0.8.2','notes',u,h,1000,2000)
  self.assertTrue(m.verify(pk,old,m.sign(seed,old)))
  self.assertEqual(old,m.canonical('0.8.2','notes',u,h))
  sig=m.sign(seed,v2);self.assertTrue(m.verify(pk,v2,sig))
  self.assertFalse(m.verify(pk,v2.replace(b'TER-DESKTOP',b'TER-ANDROID'),sig))
  self.assertFalse(m.verify(pk,m.canonical_v2('0.8.2','changed',u,h,1000,2000),sig))
  self.assertFalse(m.verify(pk,m.canonical_v2('0.8.2','notes',u,h,1001,2000),sig))
 def test_validity_boundaries_and_types(self):
  self.assertTrue(m.valid_times({'issued_at':1300,'expires_at':1400},1000))
  for i,e in [(1301,1400),(0,1000),(0,2592001),(-1,2000),(True,2000),(1.5,2000),('1',2000),(1000,1000)]:
   self.assertFalse(m.valid_times({'issued_at':i,'expires_at':e},1000))
 def test_release_refuses_missing_or_todo_checklist_before_publication_even_resume(self):
  with tempfile.TemporaryDirectory()as td:
   p=Path(td);lessons=p/'LESSONS.md';lessons.write_text('| L70 | mac,win | context | failure | cause | rule | verify |\n')
   check=p/'check.md';env={**os.environ,'TER_CANONICAL_LESSONS':str(lessons),'TER_LESSONS_CHECKLIST':str(check)}
   for content in [None,'| L70 | TODO | pending native |\n','| L70 | FAIL | blocked |\n']:
    if content is not None:check.write_text(content)
    r=subprocess.run(['bash',str(ROOT/'termitus/tools/release_ter.sh'),'--dry-run','--from','3'],env=env,capture_output=True,text=True)
    self.assertNotEqual(r.returncode,0);self.assertNotIn('3/5 upload',r.stdout);self.assertNotIn('sign latest.json',r.stdout)
 def test_server_and_site_pending_rows_also_block_release(self):
  with tempfile.TemporaryDirectory()as td:
   p=Path(td);lessons=p/'LESSONS.md';check=p/'check.md'
   lessons.write_text('| L70 | mac,win | context | failure | cause | rule | verify |\n| L56 | server | context | failure | cause | rule | verify |\n| L62 | site | context | failure | cause | rule | verify |\n')
   env={**os.environ,'TER_CANONICAL_LESSONS':str(lessons),'TER_LESSONS_CHECKLIST':str(check)}
   for pending in ['L56','L62']:
    check.write_text(''.join(f'| {key} | {"TODO" if key==pending else "OK"} | fixture evidence |\n'for key in ['L70','L56','L62']))
    r=subprocess.run(['bash',str(ROOT/'termitus/tools/release_ter.sh'),'--dry-run','--from','3'],env=env,capture_output=True,text=True)
    self.assertNotEqual(r.returncode,0);self.assertIn(pending,r.stderr+r.stdout);self.assertNotIn('3/5 upload',r.stdout)
 def test_sign_command_emits_real_dual_manifest_readable_by_legacy_verifier(self):
  from unittest import mock
  from types import SimpleNamespace
  import contextlib,io
  with tempfile.TemporaryDirectory()as td:
   p=Path(td);payload=p/'TER-0.8.2-win-x64.zip';payload.write_bytes(b'public synthetic payload')
   notes=p/'notes';notes.write_text('fixture notes');out=p/'latest.json';seed=bytes(range(32));pk=m.public_key(seed)
   args=SimpleNamespace(key='public-fixture-only',notes_file=str(notes),url_base='https://example.test/app/',mac_arm64=None,mac_x64=None,win_x64=str(payload),version='0.8.2',out=str(out))
   with mock.patch.object(m,'load_seed',return_value=seed),contextlib.redirect_stdout(io.StringIO()):m.cmd_sign(args)
   d=json.loads(out.read_text());u={k:d.get('url_'+k,'')for k in m.PLATFORMS};h={k:d['sha256'].get(k,'')for k in m.PLATFORMS}
   self.assertTrue(m.verify(pk,m.canonical(d['version'],d['notes_ru'],u,h),base64.b64decode(d['signature'])))
   self.assertTrue(m.verify(pk,m.canonical_v2(d['version'],d['notes_ru'],u,h,d['issued_at'],d['expires_at']),base64.b64decode(d['signature_v2'])))
   self.assertTrue(m.valid_times(d))
   with self.assertRaises(SystemExit)as e,contextlib.redirect_stdout(io.StringIO()):m.cmd_verify(SimpleNamespace(manifest=str(out),pubkey=base64.b64encode(pk).decode()))
   self.assertEqual(e.exception.code,0)
 def test_native_fixture_dual_and_negative_controls(self):
  import runpy,sys,contextlib,io
  from unittest import mock
  seed=bytes(range(32));pk=m.public_key(seed)
  with tempfile.TemporaryDirectory()as td:
   for variant in ['valid','legacy-only','stale']:
    out=Path(td)/variant
    def fake_dmg(argv,**kwargs):
     Path(argv[-1]).write_bytes(b'synthetic dmg')
    with mock.patch.object(sys,'argv',['make_update_fixture.py',str(out),'--version','0.8.2','--variant',variant]),mock.patch('os.urandom',return_value=seed),mock.patch('subprocess.run',side_effect=fake_dmg),contextlib.redirect_stdout(io.StringIO()):
     runpy.run_path(str(ROOT/'termitus/tools/make_update_fixture.py'),run_name='__main__')
    d=json.loads((out/'app/latest.json').read_text());u={k:d.get('url_'+k,'')for k in m.PLATFORMS};h={k:d['sha256'].get(k,'')for k in m.PLATFORMS}
    self.assertTrue(m.verify(pk,m.canonical(d['version'],d['notes_ru'],u,h),base64.b64decode(d['signature'])))
    if variant=='legacy-only':self.assertNotIn('signature_v2',d)
    else:
     self.assertTrue(m.verify(pk,m.canonical_v2(d['version'],d['notes_ru'],u,h,d['issued_at'],d['expires_at']),base64.b64decode(d['signature_v2'])))
     self.assertEqual(m.valid_times(d),variant=='valid')
if __name__=='__main__':unittest.main()
