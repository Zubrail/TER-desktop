"""Build-input safety tests; these do not substitute for native Windows tests."""
import pathlib
import subprocess
import tempfile
import unittest
import zipfile

SCRIPT = pathlib.Path(__file__).with_name('build-windows-installer.py')

class PayloadTests(unittest.TestCase):
    def validate(self, extra=None):
        with tempfile.TemporaryDirectory() as td:
            archive = pathlib.Path(td) / 'fixture.zip'
            with zipfile.ZipFile(archive, 'w') as z:
                z.writestr('TER/TER.exe', 'synthetic executable')
                z.writestr('TER/NotStoreConfigHere.txt', 'synthetic profile marker')
                if extra:
                    z.writestr(*extra)
            return subprocess.run(['python3', str(SCRIPT), str(archive), '--version', '0.7.0', '--validate-only'], capture_output=True, text=True)

    def test_normal_payload(self):
        self.assertEqual(self.validate().returncode, 0)

    def test_windows_path_traversals_rejected(self):
        for name in ['TER/../escape.exe', 'TER/bin/..\\escape.exe', 'TER/C:escape.exe', 'TER/TER.exe.', '/TER/escape.exe']:
            with self.subTest(name=name):
                self.assertNotEqual(self.validate((name, 'fixture')).returncode, 0)

    def test_case_colliding_member_rejected(self):
        self.assertNotEqual(self.validate(('TER/ter.exe', 'fixture')).returncode, 0)

    def test_symlink_member_rejected(self):
        item = zipfile.ZipInfo('TER/link')
        item.create_system = 3
        item.external_attr = 0o120777 << 16
        self.assertNotEqual(self.validate((item, '../../elsewhere')).returncode, 0)

if __name__ == '__main__':
    unittest.main()
