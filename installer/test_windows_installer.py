"""Build-input safety tests; these do not substitute for native Windows tests."""
import pathlib
import re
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

class StagingDirectoryTests(unittest.TestCase):
    def test_current_directory_leaves_staging_before_every_rename(self):
        source = SCRIPT.with_name('ter-windows.nsi').read_text(encoding='utf-8')
        section = source.split(' stage:', 1)[1].split('SectionEnd', 1)[0]
        current = None
        renames = 0
        for line in section.splitlines():
            line = line.strip()
            if line.startswith('SetOutPath '):
                current = line.split(' ', 1)[1]
            if line.startswith('Rename '):
                renames += 1
                self.assertEqual(current, '"$PLUGINSDIR"', line)
        self.assertEqual(renames, 4)
        shortcut = section.split('CreateShortcut', 1)[0]
        self.assertEqual(shortcut.rsplit('SetOutPath ', 1)[1].splitlines()[0], '"$INSTDIR"')
        rollback = section.split(' postfailed:', 1)[1]
        self.assertLess(rollback.index('SetOutPath "$PLUGINSDIR"'), rollback.index('Rename '))
        self.assertIn('$(TERInstallFailed)', section)
        self.assertIn('TER-INSTALL-$InstallStage', source)
        self.assertNotIn('was restored', section)

class InstallerLanguageTests(unittest.TestCase):
    def test_every_dialog_and_recovery_message_has_both_languages(self):
        source = SCRIPT.with_name('ter-windows.nsi').read_text(encoding='utf-8')
        for line in source.splitlines():
            if line.strip().startswith(('MessageBox ', 'DetailPrint ')):
                match = re.search(r'"\$\((TER\w+)\)"', line)
                self.assertIsNotNone(match, line)
                for language in ['ENGLISH', 'RUSSIAN']:
                    self.assertRegex(source, rf'LangString {match[1]} \$\{{LANG_{language}\}} "[^"\n]+"')

if __name__ == '__main__':
    unittest.main()
