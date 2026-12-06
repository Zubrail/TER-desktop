"""Synthetic SQLite guard checks; native app/TUN/egress are a separate Windows job."""
from contextlib import closing
import json
import os
import pathlib
import sqlite3
import subprocess
import sys
import tempfile
import unittest

HELPER = pathlib.Path(__file__).with_name('check-windows-old-profile.py')


class TunSeedTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.profile = pathlib.Path(self.tmp.name) / 'fixture'
        subprocess.run([sys.executable, str(HELPER), 'prepare', str(self.profile)], check=True)
        self.db = self.profile / 'guiConfigs' / 'guiNDB.db'
        with closing(sqlite3.connect(self.db)) as con, con:
            con.execute('CREATE TABLE ProfileItem (IndexId TEXT PRIMARY KEY, ConfigType INT, CoreType INT, ConfigVersion INT, Subid TEXT, IsSub INT, Remarks TEXT, Address TEXT, Port INT, PreSocksPort INT, DisplayLog INT, ProtoExtra TEXT, TransportExtra TEXT)')
            con.execute('CREATE TABLE SubItem (Id TEXT)')
            con.execute('CREATE TABLE RoutingItem (Id TEXT PRIMARY KEY, Remarks TEXT, Enabled INT, RuleNum INT, RuleSet TEXT)')

    def tearDown(self):
        self.tmp.cleanup()

    def seed(self, ci=True, mode='tun-seed'):
        env = os.environ.copy()
        env.update(GITHUB_ACTIONS='true' if ci else 'false', RUNNER_OS='Windows')
        return subprocess.run([sys.executable, str(HELPER), mode, str(self.profile), '--port', '23456'], env=env, capture_output=True)

    def test_exact_supported_custom_socks_freedom_shape_and_repeat(self):
        self.assertEqual(self.seed().returncode, 0)
        self.assertEqual(self.seed().returncode, 0)
        with closing(sqlite3.connect(self.db)) as con, con:
            row = con.execute('SELECT IndexId,ConfigType,CoreType,PreSocksPort FROM ProfileItem').fetchall()
        self.assertEqual(row, [('ci-custom-freedom', 2, 2, 23456)])
        config = json.loads((self.profile / 'guiConfigs' / 'guiNConfig.json').read_text(encoding='utf-8-sig'))
        self.assertTrue(config['TunModeItem']['EnableTun'])
        self.assertTrue(config['TunModeItem']['EnableLegacyProtect'])
        self.assertEqual(config['SimpleDNSItem']['RemoteDNS'], 'https://1.1.1.1/dns-query')
        self.assertEqual(config['SystemProxyItem']['SysProxyType'], 2)
        core = json.loads((self.profile / 'guiConfigs' / 'ci-freedom.json').read_text())
        self.assertEqual(core['inbounds'][0]['listen'], '127.0.0.1')
        self.assertEqual(core['inbounds'][0]['protocol'], 'socks')
        self.assertEqual(core['outbounds'], [{'tag': 'direct', 'protocol': 'freedom', 'settings': {}}])

    def test_gui_seed_is_normal_socks_and_starts_explicitly_off(self):
        self.assertEqual(self.seed(mode='gui-seed').returncode, 0)
        with closing(sqlite3.connect(self.db)) as con, con:
            row = con.execute('SELECT IndexId,ConfigType,CoreType,Address,Port,PreSocksPort FROM ProfileItem').fetchone()
        self.assertEqual(row, ('ci-gui-socks', 4, 2, '127.0.0.1', 23456, 0))
        config = json.loads((self.profile / 'guiConfigs' / 'guiNConfig.json').read_text(encoding='utf-8-sig'))
        self.assertFalse(config['TunModeItem']['EnableTun'])
        self.assertEqual(config['SpeedTestItem']['SpeedPingTestUrl'], 'https://www.gstatic.com/generate_204')
        self.assertEqual(config['SystemProxyItem']['SysProxyType'], 2)
        self.assertEqual(config['SimpleDNSItem']['RemoteDNS'], 'https://1.1.1.1/dns-query')

    def test_foreign_manual_row_is_not_deleted(self):
        with closing(sqlite3.connect(self.db)) as con, con:
            con.execute("INSERT INTO ProfileItem (IndexId) VALUES ('not-owned-by-ci')")
        before = self.db.read_bytes()
        for mode in ('tun-seed', 'gui-seed'):
            self.assertNotEqual(self.seed(mode=mode).returncode, 0)
        self.assertEqual(self.db.read_bytes(), before)
        self.assertFalse((self.profile / 'guiConfigs' / 'ci-freedom.json').exists())

    def test_non_ci_invocation_cannot_seed(self):
        for mode in ('tun-seed', 'gui-seed'):
            self.assertNotEqual(self.seed(ci=False, mode=mode).returncode, 0)
        with closing(sqlite3.connect(self.db)) as con, con:
            self.assertEqual(con.execute('SELECT COUNT(*) FROM ProfileItem').fetchone()[0], 0)


if __name__ == '__main__':
    unittest.main()
