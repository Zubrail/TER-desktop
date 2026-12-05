"""Compile the actual guard with official C#5/framework refs and native NSIS DLL.

This cross-host compiler regression is NOT native Windows PowerShell5.1 proof.
"""
import argparse
import pathlib
import shutil
import subprocess
import tempfile

p = argparse.ArgumentParser()
p.add_argument('--dotnet', required=True)
p.add_argument('--compiler', required=True)
p.add_argument('--reference-dir', type=pathlib.Path, required=True)
p.add_argument('--native-plugin', type=pathlib.Path, required=True)
a = p.parse_args()
source = pathlib.Path(__file__).parent.parent / 'termitus/overlay/ServiceLib/Services/TermitusWinProcessIdentity.cs'
with tempfile.TemporaryDirectory(prefix='ter-csc-shadow-') as td:
    root = pathlib.Path(td)
    shutil.copyfile(a.native_plugin, root / 'System.dll')
    base = [a.dotnet, a.compiler, '/nologo', '/noconfig', '/nostdlib',
            '/langversion:5', '/target:library', '/out:' + str(root / 'guard.dll'),
            '/reference:' + str(a.reference_dir / 'mscorlib.dll'),
            '/reference:' + str(a.reference_dir / 'System.Core.dll')]
    bad = subprocess.run(base + ['/reference:System.dll', str(source.resolve())], cwd=root, capture_output=True, text=True)
    assert bad.returncode != 0 and 'CS0009' in bad.stdout + bad.stderr, 'native plugin must reproduce metadata shadowing'
    good = subprocess.run(base + ['/reference:' + str(a.reference_dir / 'System.dll'), str(source.resolve())], cwd=root, capture_output=True, text=True)
    assert good.returncode == 0, good.stdout + good.stderr
print('PASS: native NSIS System.dll shadows bare reference; absolute Framework refs compile actual C#5 guard')
