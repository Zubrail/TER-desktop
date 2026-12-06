"""Synthetic old-profile fixture using stdlib SQLite; never discovers user data."""
import argparse
import json
import os
import pathlib
import sqlite3

p = argparse.ArgumentParser()
p.add_argument('mode', choices=['prepare', 'ready', 'seed', 'verify', 'generated', 'tun-seed', 'gui-seed'])
p.add_argument('profile', type=pathlib.Path)
p.add_argument('--port', type=int)
a = p.parse_args()
configs = a.profile / 'guiConfigs'
db = configs / 'guiNDB.db'
selected = 'legacy-ci-manual-profile'
password = '11111111-2222-4333-8444-555555555555'
settings = ['auto_update=0', 'all_traffic=0', 'connect_after_elevation=0', 'theme=dark', 'protocol=tcp', 'kill_switch=0']
if a.mode == 'prepare':
    configs.mkdir(parents=True, exist_ok=False)
    config = {'IndexId': '', 'SubIndexId': '', 'SystemProxyItem': {'SysProxyType': 2}, 'TunModeItem': {'EnableTun': False}, 'GuiItem': {'AutoRun': False, 'AutoUpdateInterval': 0, 'EnableStatistics': False, 'DisplayRealTimeSpeed': False}, 'UiItem': {'CurrentLanguage': 'en', 'AutoHideStartup': False}}
    (configs / 'guiNConfig.json').write_text(json.dumps(config), encoding='utf-8')
    (configs / 'ter-settings.txt').write_text('\n'.join(settings) + '\n', encoding='utf-8')
    raise SystemExit(0)
if not db.is_file():
    raise SystemExit(2)
try:
    con = sqlite3.connect(f'{db.as_uri()}?mode=rw', uri=True, timeout=1)
    columns = con.execute('PRAGMA table_info(ProfileItem)').fetchall()
    if not columns:
        raise SystemExit(2)
    if a.mode == 'ready':
        raise SystemExit(0)
    if a.mode in ('tun-seed', 'gui-seed'):
        assert os.environ.get('GITHUB_ACTIONS') == 'true' and os.environ.get('RUNNER_OS') == 'Windows'
        assert a.port is not None and 1024 < a.port < 65535
        assert con.execute('SELECT COUNT(*) FROM SubItem').fetchone()[0] == 0
        assert con.execute('SELECT IndexId FROM ProfileItem').fetchall() in ([], [('ci-custom-freedom',)], [('ci-gui-socks',)])
        con.execute('DELETE FROM ProfileItem')  # Pristine disposable CI fixture only, checked by caller.
        source = configs / 'ci-freedom.json'
        assert not source.is_symlink()
        source.write_text(json.dumps({'log': {'loglevel': 'none'}, 'inbounds': [
            {'tag': 'ci-local-socks', 'listen': '127.0.0.1', 'port': a.port, 'protocol': 'socks',
             'settings': {'auth': 'noauth', 'udp': True}}],
            'outbounds': [{'tag': 'direct', 'protocol': 'freedom', 'settings': {}}]}), encoding='utf-8')
        values = {row[1]: (0 if any(t in row[2].upper() for t in ['INT', 'REAL', 'FLOAT', 'NUMERIC']) else '') for row in columns}
        values.update(IndexId='ci-custom-freedom', ConfigType=2, CoreType=2, ConfigVersion=4,
                      Subid='', IsSub=0, Remarks='Synthetic local freedom TUN', Address=str(source),
                      PreSocksPort=a.port, DisplayLog=0, ProtoExtra='{}', TransportExtra='{}')
        if a.mode == 'gui-seed':
            values.update(IndexId='ci-gui-socks', ConfigType=4, Address='127.0.0.1', Port=a.port, PreSocksPort=0, Remarks='Synthetic GUI SOCKS')
        actual = [row[1] for row in columns]
        quoted = ','.join('"' + name.replace('"', '""') + '"' for name in actual)
        con.execute(f'INSERT INTO ProfileItem ({quoted}) VALUES ({",".join("?" for _ in actual)})', [values[name] for name in actual])
        routing = {row[1]: (0 if 'INT' in row[2].upper() else '') for row in con.execute('PRAGMA table_info(RoutingItem)')}
        routing.update(Id='ci-full-tun', Remarks='Synthetic full TUN', Enabled=1, RuleNum=1,
                       RuleSet=json.dumps([{'port': '0-65535', 'outboundTag': 'proxy', 'enabled': True}]))
        names = list(routing)
        con.execute(f'INSERT OR REPLACE INTO RoutingItem ({",".join(chr(34)+n+chr(34) for n in names)}) VALUES ({",".join("?" for _ in names)})', [routing[n] for n in names])
        con.commit()
        config_path = configs / 'guiNConfig.json'
        config = json.loads(config_path.read_text(encoding='utf-8-sig'))
        config['IndexId'] = 'ci-gui-socks' if a.mode == 'gui-seed' else 'ci-custom-freedom'
        config.setdefault('TunModeItem', {}).update(EnableTun=a.mode != 'gui-seed', EnableLegacyProtect=True, AutoRoute=True, StrictRoute=True)
        config.setdefault('SystemProxyItem', {})['SysProxyType'] = 2
        config.setdefault('RoutingBasicItem', {}).update(RoutingIndexId='ci-full-tun', DomainStrategy='AsIs')
        config.setdefault('SimpleDNSItem', {}).update(DirectDNS='1.1.1.1', RemoteDNS='https://1.1.1.1/dns-query', BootstrapDNS='1.1.1.1', FakeIP=False)
        if a.mode == 'gui-seed':
            config.setdefault('SpeedTestItem', {})['SpeedPingTestUrl'] = 'https://www.gstatic.com/generate_204'
        config_path.write_text(json.dumps(config), encoding='utf-8')
        (configs / 'ter-settings.txt').write_text('auto_update=0\nall_traffic=1\nconnect_after_elevation=0\nkill_switch=0\nprotocol=tcp\n', encoding='utf-8')
        raise SystemExit(0)
    if a.mode == 'seed':
        assert con.execute('SELECT COUNT(*) FROM ProfileItem').fetchone()[0] == 0
        assert con.execute('SELECT COUNT(*) FROM SubItem').fetchone()[0] == 0
        values = {row[1]: (0 if any(t in row[2].upper() for t in ['INT', 'REAL', 'FLOAT', 'NUMERIC']) else '') for row in columns}
        values.update(IndexId=selected, ConfigType=1, CoreType=None, ConfigVersion=4, Subid='', IsSub=0, Remarks='Synthetic old public profile', Address='192.0.2.1', Port=9, Password=password, Id=password, Network='tcp', ProtoExtra='{}', TransportExtra='{}')
        actual = [row[1] for row in columns]
        quoted = ','.join('"' + name.replace('"', '""') + '"' for name in actual)
        con.execute(f'INSERT INTO ProfileItem ({quoted}) VALUES ({",".join("?" for _ in actual)})', [values[name] for name in actual])
        con.commit()
        config_path = configs / 'guiNConfig.json'
        config = json.loads(config_path.read_text(encoding='utf-8-sig'))
        config['IndexId'] = selected
        config_path.write_text(json.dumps(config), encoding='utf-8')
        raise SystemExit(0)
    row = con.execute('SELECT IndexId,ConfigType,Address,Port,Password,Subid,IsSub FROM ProfileItem').fetchall()
    assert row == [(selected, 1, '192.0.2.1', 9, password, '', 0)], 'Synthetic legacy profile changed'
    assert con.execute('SELECT COUNT(*) FROM SubItem').fetchone()[0] == 0, 'Unexpected subscription/account row'
    current_settings = (configs / 'ter-settings.txt').read_text(encoding='utf-8-sig').splitlines()
    assert all(value in current_settings for value in settings), 'Settings changed'
    assert not any(line.startswith(('trial_code=', 'trial_info=')) and line.split('=', 1)[1] for line in current_settings), 'Unexpected trial state'
    config = json.loads((configs / 'guiNConfig.json').read_text(encoding='utf-8-sig'))
    assert config['IndexId'] == selected
    assert config['SystemProxyItem']['SysProxyType'] == 2 and not config['TunModeItem']['EnableTun']
    if a.mode == 'generated':
        generated = a.profile / 'binConfigs' / 'config.json'
        if not generated.is_file():
            raise SystemExit(2)
        text = generated.read_text(encoding='utf-8-sig')
        json.loads(text)
        if '192.0.2.1' not in text or password not in text:
            raise SystemExit(2)
except sqlite3.OperationalError:
    raise SystemExit(2)
finally:
    if 'con' in locals():
        con.close()
