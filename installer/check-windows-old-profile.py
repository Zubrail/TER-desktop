"""Synthetic old-profile fixture using stdlib SQLite; never discovers user data."""
import argparse
import json
import pathlib
import sqlite3

p = argparse.ArgumentParser()
p.add_argument('mode', choices=['prepare', 'ready', 'seed', 'verify', 'generated'])
p.add_argument('profile', type=pathlib.Path)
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
