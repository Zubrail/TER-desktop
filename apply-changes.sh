#!/usr/bin/env bash
# apply-changes.sh — применяет ребрендинг TeRMiTuS к склонированному v2rayN.
# Идемпотентный: повторный запуск не ломает уже изменённое. Делает *.bak рядом с файлами.
#
# Использование:
#   bash apply-changes.sh [путь-к-upstream] [--rename-assembly]
# По умолчанию путь-к-upstream = ./upstream
#
# Что делает (см. BRANDING.md):
#   1) AppName / AutoRunName / папка данных  -> TeRMiTuS
#   2) строки "v2rayN" в ResUI*.resx и Views/*.axaml -> TeRMiTuS
#   3) package-osx.sh: CFBundleIdentifier/Name/DisplayName + имя .app -> бренд
#   4) (опц. --rename-assembly) AssemblyName + avares:// -> TeRMiTuS
#   5) (если есть утилиты) генерирует иконки из app_spec/mockups/d_icon_512.svg
set -euo pipefail

APP_NAME="TER"
BUNDLE_ID="online.termitus.desktop"
# Internal data folder name (only used in the rarely-hit V2RAYN_LOCAL_APPLICATION_DATA
# code path of Utils.StartupPath; the .app build stores data via AppName-independent
# LocalApplicationData/TeRMiTuS). Kept as is so existing installs keep their profiles.
DATA_DIR="TeRMiTuS"
RENAME_ASSEMBLY=0
SELF_DIR="$(cd "$(dirname "$0")" && pwd)"
# Single source of truth for the TER version (window title, Info.plist, dmg name).
TER_VERSION="$(tr -d ' \n' < "$SELF_DIR/VERSION" 2>/dev/null || true)"
[ -n "$TER_VERSION" ] || { echo "ОШИБКА: нет файла VERSION рядом с apply-changes.sh"; exit 1; }

UP="${1:-./upstream}"
[ "${2:-}" = "--rename-assembly" ] && RENAME_ASSEMBLY=1
[ "${1:-}" = "--rename-assembly" ] && { RENAME_ASSEMBLY=1; UP="./upstream"; }

ROOT="$UP/v2rayN"
[ -d "$ROOT" ] || { echo "ОШИБКА: не найден $ROOT — укажи путь к upstream v2rayN"; exit 1; }

note() { printf '  • %s\n' "$*"; }
# sed in-place, портируемо для macOS (BSD) и Linux (GNU)
sedi() { if sed --version >/dev/null 2>&1; then sed -i "$@"; else sed -i '' "$@"; fi; }
backup() { [ -f "$1.bak" ] || cp "$1" "$1.bak"; }

# CVE-2026-142212: keep the pinned upstream YAML API, with its patched release.
YAML_PACKAGES="$ROOT/Directory.Packages.props"
if grep -Fq 'Include="YamlDotNet" Version="18.1.0"' "$YAML_PACKAGES"; then
  backup "$YAML_PACKAGES"
  sedi 's/Include="YamlDotNet" Version="18.1.0"/Include="YamlDotNet" Version="18.1.2"/' "$YAML_PACKAGES"
fi
grep -Fq 'Include="YamlDotNet" Version="18.1.2"' "$YAML_PACKAGES" || {
  echo "ОШИБКА: неожиданный pin YamlDotNet; требуется проверка зависимости"; exit 1;
}

# BEGIN TER QUIT CLEANUP
# Saving preferences must never bypass awaited core cleanup on normal Quit.
AMG_QUIT="$ROOT/ServiceLib/Manager/AppManager.cs"
backup "$AMG_QUIT"
python3 - "$AMG_QUIT" <<'PYQUIT'
from pathlib import Path
import sys
p = Path(sys.argv[1])
s = p.read_text()
a = s.rfind('    public async Task', 0, s.index(' AppExitAsync(bool needShutdown)'))
b = s.index('\n    public void Shutdown', a)
method = s[a:b]
if 'TER quit: cleanup belongs to finally' not in method and '// TER confirmed stop contract' not in s:
    old = '            await CoreManager.Instance.CoreStop();\n            StatisticsManager.Instance.Close();\n'
    end_log = '            Logging.SaveLog("AppExitAsync End");\n'
    anchor = '        finally\n        {\n'
    cleanup = """        finally
        {
            // TER quit: cleanup belongs to finally, even if saving preferences fails.
            try
            {
                await CoreManager.Instance.CoreStop();
                StatisticsManager.Instance.Close();
                Logging.SaveLog("AppExitAsync End");
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"TER quit: cleanup failed ({ex.GetType().Name})");
            }
"""
    if method.count(old) != 1 or method.count(anchor) != 1 or method.count(end_log) != 1:
        raise SystemExit('ERROR: AppExitAsync cleanup anchors changed')
    method = method.replace(old, '').replace(end_log, '').replace(anchor, cleanup)
    p.write_text(s[:a] + method + s[b:])
PYQUIT
# END TER QUIT CLEANUP

echo "==> 1/5 AppName, AutoRunName, папка данных"
G="$ROOT/ServiceLib/Global.cs"
U="$ROOT/ServiceLib/Common/Utils.cs"
backup "$G"; backup "$U"
# perl, not sed: works whatever the previous brand value was (v2rayN, TeRMiTuS, ...)
perl -pi -e "s/(public const string AppName = )\"[^\"]*\";/\\1\"$APP_NAME\";/" "$G"
perl -pi -e "s/(public const string AutoRunName = )\"[^\"]*\";/\\1\"${APP_NAME}AutoRun\";/" "$G"
# папка данных в Utils.cs: ...SpecialFolder.LocalApplicationData), "v2rayN")
sedi "s/LocalApplicationData), \"v2rayN\")/LocalApplicationData), \"$DATA_DIR\")/" "$U"
note "Global.cs AppName=$APP_NAME ; Utils.cs data dir=$DATA_DIR"

echo "==> 2/5 строки интерфейса (ResUI*.resx, Views/*.axaml)"
# Только ЗНАЧЕНИЯ строк: заменяем целое слово v2rayN -> TeRMiTuS. Ключи ресурсов (name="...")
# не содержат слова v2rayN как значения, поэтому замена слова безопасна. Делаем бэкапы.
# perl (BSD sed on macOS has no \b -- in 0.1.0 this step silently replaced nothing).
# Only inside <value>...</value> / Title="..."; never next to '/' or a word char, so
# URLs like github.com/2dust/v2rayN/discussions and avares://v2rayN stay intact.
find "$ROOT/ServiceLib/Resx" -name 'ResUI*.resx' -print0 | while IFS= read -r -d '' f; do
  backup "$f"
  BRAND_NAME="$APP_NAME" perl -pi -e 's{(<value>)(.*?)(</value>)}{my ($x,$y,$z)=($1,$2,$3); $y =~ s/(?<![\w\/.:])(?:v2rayN|TeRMiTuS)(?![\w\/])/$ENV{BRAND_NAME}/g; $x.$y.$z}ge' "$f"
done
find "$ROOT/v2rayN.Desktop/Views" -name '*.axaml' -print0 | while IFS= read -r -d '' f; do
  if grep -q 'Title="v2rayN"' "$f"; then backup "$f"; perl -pi -e "s/Title=\"v2rayN\"/Title=\"$APP_NAME\"/g" "$f"; fi
done
# App.axaml Name= brands the macOS application/Hide labels.
# About is branded separately by TermitusApplicationMenu; Name alone leaves About Avalonia.
AXN="$ROOT/v2rayN.Desktop/App.axaml"
[ -f "$AXN" ] && { backup "$AXN"; perl -pi -e "s/^(\s*)Name=\"[^\"]*\"/\\1Name=\"$APP_NAME\"/" "$AXN"; }
note "строки v2rayN -> $APP_NAME в resx и axaml"

echo "==> 3/5 macOS .app (package-osx.sh)"
P="$UP/package-osx.sh"
if [ -f "$P" ]; then
  backup "$P"
  sedi "s#<string>2dust.v2rayN</string>#<string>$BUNDLE_ID</string>#" "$P"
  # CFBundleName / CFBundleDisplayName значения v2rayN -> бренд (но НЕ CFBundleExecutable)
  sedi "s#<key>CFBundleName</key>\n  <string>v2rayN</string>#<key>CFBundleName</key>\n  <string>$APP_NAME</string>#" "$P" 2>/dev/null || true
  # построчная замена отображаемых имён (CFBundleExecutable оставляем = v2rayN)
  perl -0777 -pi -e "s{(<key>CFBundleDisplayName</key>\s*<string>)v2rayN(</string>)}{\${1}$APP_NAME\${2}}g" "$P"
  perl -0777 -pi -e "s{(<key>CFBundleName</key>\s*<string>)v2rayN(</string>)}{\${1}$APP_NAME\${2}}g" "$P"
  # имя .app и папки пакета: v2rayN.app -> TeRMiTuS.app  (CFBundleExecutable строкой ниже не трогаем)
  sedi "s#v2rayN\.app#$APP_NAME.app#g" "$P"
  note "package-osx.sh: bundle id=$BUNDLE_ID, .app=$APP_NAME.app (executable=v2rayN)"
else
  note "package-osx.sh не найден — пропуск (не macOS-сборка?)"
fi

echo "==> 4/5 AssemblyName"
if [ "$RENAME_ASSEMBLY" = "1" ]; then
  CS="$ROOT/v2rayN.Desktop/v2rayN.Desktop.csproj"
  backup "$CS"
  sedi "s#<AssemblyName>v2rayN</AssemblyName>#<AssemblyName>$APP_NAME</AssemblyName>#" "$CS"
  backup "$G"; sedi "s#avares://v2rayN/Assets/#avares://$APP_NAME/Assets/#" "$G"
  # прочие avares://v2rayN/ в axaml
  find "$ROOT" -name '*.axaml' -print0 | while IFS= read -r -d '' f; do
    if grep -q 'avares://v2rayN' "$f"; then backup "$f"; sedi "s#avares://v2rayN#avares://$APP_NAME#g" "$f"; fi
  done
  # исполняемый файл в package-osx.sh теперь TeRMiTuS
  [ -f "$P" ] && sedi "s#<string>v2rayN</string>#<string>$APP_NAME</string>#; s#MacOS/v2rayN#MacOS/$APP_NAME#g" "$P" || true
  note "AssemblyName=$APP_NAME + avares:// обновлены (ПРОВЕРИТЬ сборкой!)"
else
  note "AssemblyName оставлен v2rayN (безопасно). Для смены — флаг --rename-assembly"
fi

OVERLAY="$SELF_DIR/termitus/overlay"

echo "==> TLS без Network.framework (15.10: .NET 10 падал NullReference в SafeDeleteNwContext на macOS 26)"
DCSPROJ="$ROOT/v2rayN.Desktop/v2rayN.Desktop.csproj"
grep -q 'Include="System.Net.Security.UseNetworkFramework" Value="true"' "$DCSPROJ" \
  || grep -q 'Include="System.Net.Security.UseNetworkFramework" Value="false"' "$DCSPROJ" \
  || { echo "ОШИБКА: в $DCSPROJ не найден переключатель UseNetworkFramework (upstream изменился?)"; exit 1; }
perl -pi -e 's{(Include="System\.Net\.Security\.UseNetworkFramework" Value=")true(")}{${1}false${2}}' "$DCSPROJ"

echo "==> версия TER $TER_VERSION (заголовок окна, User-Agent, Info.plist)"
DBP="$ROOT/Directory.Build.props"
backup "$DBP"
perl -pi -e "s{<Version>[^<]*</Version>}{<Version>$TER_VERSION</Version>}" "$DBP"
# Title "TER 0.1.1" instead of upstream "v2rayN - V7.25.4 - Arm64"; UA "TER/0.1.1".
backup "$U"
perl -0777 -pi -e 's{\$"\{Global\.AppName\} - V\{GetVersionInfo\(\)\} - \{RuntimeInformation\.ProcessArchitecture\}"}{\$"{Global.AppName} {GetVersionInfo()}"}' "$U"
grep -q '$"{Global.AppName} {GetVersionInfo()}"' "$U" || { echo "ОШИБКА: не удалось пропатчить Utils.GetVersion"; exit 1; }
note "Directory.Build.props Version=$TER_VERSION ; заголовок окна = \"$APP_NAME $TER_VERSION\""

echo "==> 5/7 иконки"
# Предпочитаем заранее сгенерированные иконки TeRMiTuS (termitus/overlay/icons).
# Если их нет, но есть rsvg-convert+iconutil — генерируем из d_icon_512.svg на месте.
ICON_SRC="$OVERLAY/icons"
if [ -f "$ICON_SRC/v2rayN.icns" ]; then
  cp "$ICON_SRC/v2rayN.icns" "$ROOT/v2rayN.Desktop/v2rayN.icns"
  cp "$ICON_SRC/v2rayN.png"  "$ROOT/v2rayN.Desktop/v2rayN.png"
  [ -f "$ICON_SRC/v2rayN.ico" ] && cp "$ICON_SRC/v2rayN.ico" "$ROOT/v2rayN.Desktop/Assets/v2rayN.ico"
  for n in 1 2 3 4; do
    [ -f "$ICON_SRC/NotifyIcon$n.ico" ] && cp "$ICON_SRC/NotifyIcon$n.ico" "$ROOT/v2rayN.Desktop/Assets/NotifyIcon$n.ico"
  done
  note "иконки TeRMiTuS установлены из termitus/overlay/icons (.icns/.png/.ico/трей)"
else
  SVG="$(cd "$UP/.." 2>/dev/null && pwd)/app_spec/mockups/d_icon_512.svg"
  [ -f "$SVG" ] || SVG="./app_spec/mockups/d_icon_512.svg"
  if [ -f "$SVG" ] && command -v rsvg-convert >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1; then
    TMP="$(mktemp -d)"; ICONSET="$TMP/icon.iconset"; mkdir -p "$ICONSET"
    for s in 16 32 128 256 512; do
      rsvg-convert -w $s -h $s "$SVG" -o "$ICONSET/icon_${s}x${s}.png"
      rsvg-convert -w $((s*2)) -h $((s*2)) "$SVG" -o "$ICONSET/icon_${s}x${s}@2x.png"
    done
    iconutil -c icns "$ICONSET" -o "$ROOT/v2rayN.Desktop/v2rayN.icns"
    rsvg-convert -w 512 -h 512 "$SVG" -o "$ROOT/v2rayN.Desktop/v2rayN.png"
    note "иконки .icns/.png сгенерированы из d_icon_512.svg"
    rm -rf "$TMP"
  else
    note "пропуск иконок: нет готовых и нет утилит (rsvg-convert/iconutil). См. BRANDING.md п.5"
  fi
fi

echo "==> 6/7 исходники фич TeRMiTuS (overlay) -> upstream"
if [ -d "$OVERLAY" ]; then
  # Every file under overlay/ServiceLib and overlay/v2rayN.Desktop is OUR new file
  # (Termitus*.cs/.axaml); copy the trees so new files need no script change.
  (cd "$OVERLAY" && find ServiceLib ServiceLib.Tests v2rayN.Desktop -type f 2>/dev/null) | while IFS= read -r rel; do
    mkdir -p "$ROOT/$(dirname "$rel")"; cp "$OVERLAY/$rel" "$ROOT/$rel"
  done
  note "скопированы VM/View/сервисы/тема TER (overlay/ServiceLib, overlay/v2rayN.Desktop)"
else
  note "overlay не найден ($OVERLAY) — пропуск фич"
fi

echo "==> 7/7 точечная интеграция в существующие файлы (идемпотентно)"
# App.axaml: подключить тему TeRMiTuS
AX="$ROOT/v2rayN.Desktop/App.axaml"
if [ -f "$AX" ] && ! grep -q "TermitusTheme.axaml" "$AX"; then
  backup "$AX"
  perl -0777 -pi -e 's{(<ResourceInclude Source="Assets/GlobalResources.axaml" />)}{$1\n                <ResourceInclude Source="Assets/TermitusTheme.axaml" />}' "$AX"
  note "App.axaml: подключена TermitusTheme.axaml"
fi

# SimpleViewLocator.cs (Desktop): зарегистрировать home view
VL="$ROOT/v2rayN.Desktop/Common/SimpleViewLocator.cs"
if [ -f "$VL" ] && ! grep -q "TermitusHomeViewModel" "$VL"; then
  backup "$VL"
  perl -0777 -pi -e 's{(RegisterViewFactory<ThemeSettingViewModel, ThemeSettingView>\(\);)}{$1\n        RegisterViewFactory<TermitusHomeViewModel, TermitusHomeView>();}' "$VL"
  note "SimpleViewLocator.cs: зарегистрирован TermitusHomeView"
fi

# MainWindow.axaml: простой интерфейс TER на всё окно поверх полного (upstream) UI.
# Всегда патчим от чистого upstream (.bak), чтобы смена схемы не наслаивалась.
MWX="$ROOT/v2rayN.Desktop/Views/MainWindow.axaml"
if [ -f "$MWX" ]; then
  backup "$MWX"; cp "$MWX.bak" "$MWX"
  # Owner-requested bounded desktop canvas. Native minimize/tray behavior is unchanged.
  perl -0777 -pi -e 's/Width="1200"/Width="960"/; s/Height="800"/Height="740"/; s/MinWidth="600"/MinWidth="780" MinHeight="600"/' "$MWX"
  grep -q 'MinWidth="780" MinHeight="600"' "$MWX" || { echo "ОШИБКА: границы размера TER не применены"; exit 1; }
  perl -0777 -pi -e 's{(<ContentControl x:Name="conTheme" DockPanel.Dock="Right" />)}{$1\n                <Button x:Name="btnTermHome" DockPanel.Dock="Right" Margin="4,0" Content="← Простой режим" ToolTip.Tip="Вернуться в простой интерфейс TER" />}' "$MWX"
  perl -0777 -pi -e 's{(<dialogHost:DialogHost[^>]*>)\n        <DockPanel>}{$1\n        <Grid>\n        <DockPanel x:Name="dockTermAdvanced" IsVisible="False">}' "$MWX"
  perl -0777 -pi -e 's{        </DockPanel>\n    </dialogHost:DialogHost>}{        </DockPanel>\n        <ContentControl x:Name="contentTermitusHome" />\n        </Grid>\n    </dialogHost:DialogHost>}' "$MWX"
  grep -q 'dockTermAdvanced' "$MWX" && grep -q 'contentTermitusHome' "$MWX" || { echo "ОШИБКА: MainWindow.axaml не пропатчен"; exit 1; }
  note "MainWindow.axaml: простой интерфейс на всё окно, полный — по «Для опытных»"
fi

# MainWindow.axaml.cs: создать home VM, переключать простой/полный интерфейс
MWC="$ROOT/v2rayN.Desktop/Views/MainWindow.axaml.cs"
if [ -f "$MWC" ]; then
  backup "$MWC"; cp "$MWC.bak" "$MWC"
  perl -0777 -pi -e 's{(private bool _blCloseByUser = false;)}{$1\n    private TermitusHomeViewModel\? _termitusHomeVm;}' "$MWC"
  perl -0777 -pi -e 's{(menuClose\.Click \+= MenuClose_Click;)}{$1\n        btnTermHome.Click += (_, _) => \{ Title = ServiceLib.Services.TermitusWinTitle.For(false); contentTermitusHome.IsVisible = true; dockTermAdvanced.IsVisible = false; _ = _termitusHomeVm?.RefreshStateAsync(); \};\n        menuPromotion.IsVisible = false; // TER: hide upstream third-party promotion link}' "$MWC"
  perl -0777 -pi -e 's{(this\.OneWayBind\(ViewModel, vm => vm\.StatusBarViewModel, v => v\.contentStatusBarView\.Content\)\.DisposeWith\(disposables\);)}{$1\n\n            _termitusHomeVm = new TermitusHomeViewModel(ViewModel);\n            contentTermitusHome.Content = _termitusHomeVm;\n            _termitusHomeVm.ShowAdvancedRequested\n                .AsObservable()\n                .ObserveOn(RxSchedulers.MainThreadScheduler)\n                .Subscribe(_ => \{ Title = ServiceLib.Services.TermitusWinTitle.For(true); contentTermitusHome.IsVisible = false; dockTermAdvanced.IsVisible = true; \})\n                .DisposeWith(disposables);}' "$MWC"
  # 0.6.5: «TER» only in the simple interface (no «Запущено без прав администратора» for normal users); admin note stays in the advanced one
  perl -0777 -pi -e 's{Title = \$"\{Utils\.GetVersion\(\)\} - \{\(Utils\.IsAdministrator\(\) \? ResUI\.RunAsAdmin : ResUI\.NotRunAsAdmin\)\}";}{Title = ServiceLib.Services.TermitusWinTitle.For(false); // TER 0.6.5}' "$MWC"
  [ "$(grep -c 'TermitusWinTitle' "$MWC")" -ge 3 ] || { echo "ОШИБКА: MainWindow.axaml.cs (заголовок окна) не пропатчен"; exit 1; }
  [ "$(grep -c '_termitusHomeVm' "$MWC")" -ge 4 ] || { echo "ОШИБКА: MainWindow.axaml.cs не пропатчен"; exit 1; }
  note "MainWindow.axaml.cs: переключение простой/полный интерфейс"
fi

# ProfileExManager.cs: upstream real-ping runs servers in parallel and every
# result calls IndexIdEnqueue on a plain Queue<string> -> "ArgumentOutOfRange
# Array.IndexOf" races, delay results get lost (servers look dead). Make it a
# ConcurrentQueue (05.10, seen in TER 0.3.0 logs).
PEM="$ROOT/ServiceLib/Manager/ProfileExManager.cs"
if [ -f "$PEM" ]; then
  backup "$PEM"; cp "$PEM.bak" "$PEM"
  perl -0777 -pi -e 's{private readonly Queue<string> _queIndexIds = new\(\);}{private readonly ConcurrentQueue<string> _queIndexIds = new(); // TER: thread-safe, real-ping runs in parallel}' "$PEM"
  perl -0777 -pi -e 's{var id = _queIndexIds\.Dequeue\(\);}{if (!_queIndexIds.TryDequeue(out var id)) \{ break; \}}' "$PEM"
  grep -q 'ConcurrentQueue<string> _queIndexIds' "$PEM" && grep -q 'TryDequeue(out var id)' "$PEM" || { echo "ОШИБКА: ProfileExManager.cs не пропатчен"; exit 1; }
  note "ProfileExManager.cs: потокобезопасная очередь результатов пинга"
fi

# UpdateService.cs: self-update of the APP (not cores) pulled 2dust/v2rayN
# releases -- installing one would silently replace TER with stock v2rayN.
# Disabled until TER ships its own signed update channel (termitus.online).
UPS="$ROOT/ServiceLib/Services/UpdateService.cs"
if [ -f "$UPS" ] && ! grep -q "TER: app self-update disabled" "$UPS"; then
  backup "$UPS"
  perl -0777 -pi -e 's{(public async Task CheckUpdateGuiN\(bool preRelease, bool blProxy = true, CancellationToken cancellationToken = default\)\n    \{\n)}{$1        // TER: app self-update disabled -- upstream feed is 2dust/v2rayN, which would replace TER.\n        await UpdateFunc(false, "Обновления TER приходят с сайта termitus.online");\n        return;\n}' "$UPS"
  note "UpdateService.cs: самообновление приложения с 2dust/v2rayN отключено"
fi

# TaskManager.cs: upstream's background "check update" task still polled GitHub
# for new v2rayN/core releases and lit the «Доступно обновление» button in the
# advanced window (seen live by the owner, 0.6.0) -- pressing it leads to the
# stock v2rayN updater. TER updates only via its own signed channel (0.6.1).
TM="$ROOT/ServiceLib/Manager/TaskManager.cs"
if [ -f "$TM" ] && ! grep -q "TER: upstream update check disabled" "$TM"; then
  backup "$TM"
  perl -0777 -pi -e 's{(private async Task UpdateTaskRunCheckUpdate\(\)\n    \{\n)}{$1        // TER: upstream update check disabled -- TER updates come from termitus.online (signed).\n        await Task.CompletedTask;\n        return;\n}' "$TM"
  grep -q "TER: upstream update check disabled" "$TM" || { echo "ОШИБКА: TaskManager.cs не пропатчен"; exit 1; }
  note "TaskManager.cs: фоновая проверка обновлений v2rayN/ядер с GitHub отключена"
fi

# ConfigHandler.LoadConfig: Russian UI by default (upstream: zh for Chinese locale,
# otherwise English) + TER one-time config migrations (TermitusDefaults).
CH="$ROOT/ServiceLib/Handler/ConfigHandler.cs"
if [ -f "$CH" ] && ! grep -q "TermitusDefaults.OnConfigLoaded" "$CH"; then
  backup "$CH"
  perl -0777 -pi -e 's{(if \(config\.UiItem\.CurrentLanguage\.IsNullOrEmpty\(\)\)\n        \{\n)            config\.UiItem\.CurrentLanguage = Thread\.CurrentThread\.CurrentCulture\.TwoLetterISOLanguageName\.Equals\("zh", StringComparison\.CurrentCultureIgnoreCase\)\n                \? Global\.Languages\.First\(\)\n                : Global\.Languages\[2\];\n        \}\n}{$1            config.UiItem.CurrentLanguage = TermitusDefaults.DefaultLanguage; // TER: Russian by default\n        \}\n        TermitusDefaults.OnConfigLoaded(config);\n}' "$CH"
  grep -q "TermitusDefaults.OnConfigLoaded" "$CH" || { echo "ОШИБКА: не удалось пропатчить LoadConfig"; exit 1; }
  note "ConfigHandler.LoadConfig: язык по умолчанию ru + миграции TER"
fi

# ConfigHandler.InitBuiltinRouting: create the RU (runetfreedom RUv1) routing set
# offline instead of upstream's Chinese "V4-绕过大陆(Whitelist)" defaults.
if [ -f "$CH" ] && ! grep -q "TermitusRussiaPreset.EnsureRoutingAsync" "$CH"; then
  backup "$CH"
  perl -0777 -pi -e 's{(            items = await AppManager\.Instance\.RoutingItems\(\);\n        \}\n)(\n        if \(!blImportAdvancedRules && items\.Count\(\) > 0\))}{$1\n        // TER: Russian routing preset (offline, embedded) instead of the Chinese built-ins.\n        if (!blImportAdvancedRules && await TermitusRussiaPreset.EnsureRoutingAsync(config))\n        \{\n            items = await AppManager.Instance.RoutingItems();\n        \}\n$2}' "$CH"
  grep -q "TermitusRussiaPreset.EnsureRoutingAsync" "$CH" || { echo "ОШИБКА: не удалось пропатчить InitBuiltinRouting"; exit 1; }
  note "ConfigHandler.InitBuiltinRouting: маршрутизация RU (RUv1, «Всё, кроме РФ») по умолчанию"
fi

# CoreManager.Init: upstream copies bundled bin/ to the data dir WITHOUT overwrite,
# so an upgrade would keep geo files lacking the RU categories. Sync by marker.
CM="$ROOT/ServiceLib/Manager/CoreManager.cs"
if [ -f "$CM" ] && ! grep -q "TermitusRussiaPreset.SyncBundledGeoFiles" "$CM"; then
  backup "$CM"
  perl -0777 -pi -e 's{(                FileUtils\.CopyDirectory\(fromPath, toPath, true, false\);\n)}{$1                TermitusRussiaPreset.SyncBundledGeoFiles(fromPath, toPath); // TER\n}' "$CM"
  grep -q "TermitusRussiaPreset.SyncBundledGeoFiles" "$CM" || { echo "ОШИБКА: не удалось пропатчить CoreManager"; exit 1; }
  note "CoreManager.Init: geo-файлы из .app обновляются при смене релиза runetfreedom"
fi

# ---- TER 0.6.5: cores follow the app (upstream never overwrites bin\xray / bin\sing_box in the data dir, so an updated
# xray/sing-box shipped with a new TER would never take effect). At startup (cores are not running) refresh the changed ones.
if [ -f "$CM" ] && ! grep -q "TermitusCoreSync.Refresh" "$CM"; then
  backup "$CM"
  perl -0777 -pi -e 's{(                TermitusRussiaPreset\.SyncBundledGeoFiles\(fromPath, toPath\); // TER\n)}{$1                TermitusCoreSync.Refresh(fromPath, toPath); // TER 0.6.5\n}' "$CM"
  grep -q "TermitusCoreSync.Refresh" "$CM" || { echo "ОШИБКА: не удалось пропатчить CoreManager (ядра)"; exit 1; }
  note "CoreManager.Init: изменившиеся ядра (xray/sing-box) из программы заменяют копии в папке данных"
fi

# ---- TER 0.6.5: nothing usable on localhost in «Весь трафик» (TUN) mode (TermitusLocalGuard) ----
# Hooks (all idempotent, each guarded by its own marker):
#  1. ConfigHandler.GetPreSocksItem: new password + random port for the xray->sing-box chain at every start (TUN chain),
#     disarmed otherwise. 2. xray mixed inbound: password auth + the random port. 3. xray metrics: not created while armed.
#  4. sing-box clash_api: random secret; our clients send it (HttpClientHelper handler, traffic websocket ?token=).
#  5. AppManager: random per-run state ports, GetLocalPort(socks) = the random chain port while armed.
#  6. Upstream's own socks5 WebProxy calls get the credentials.
patch_once() { # file marker perl-expression description
  local f="$1" marker="$2" expr="$3" desc="$4"
  [ -f "$f" ] || return 0
  grep -qF "$marker" "$f" && return 0
  backup "$f"
  perl -0777 -pi -e "$expr" "$f"
  grep -qF "$marker" "$f" || { echo "ОШИБКА: не удалось пропатчить: $desc"; exit 1; }
  note "$desc"
}
SVC="$ROOT/ServiceLib/Services"
AMG="$ROOT/ServiceLib/Manager/AppManager.cs"
patch_once "$CH" 'TermitusLocalGuard.Disarm' 's{(public static ProfileItem\? GetPreSocksItem\(Config config, ProfileItem node, ECoreType coreType\)\n    \{\n)}{$1        TermitusLocalGuard.Disarm(); // TER 0.6.5: re-armed below only for the TUN chain\n}' "ConfigHandler.GetPreSocksItem: сброс защиты локального порта"
patch_once "$CH" 'TermitusLocalGuard.Arm' 's{(            itemSocks = new ProfileItem\(\)\n            \{\n                CoreType = ECoreType\.sing_box,\n                ConfigType = EConfigType\.SOCKS,\n                Address = Global\.Loopback,\n                Port = AppManager\.Instance\.GetLocalPort\(EInboundProtocol\.socks\))\n}{            TermitusLocalGuard.Arm(); // TER 0.6.5: fresh password + random port for this start\n$1,\n                Username = TermitusLocalGuard.User!,\n                Password = TermitusLocalGuard.Pass!,\n}' "ConfigHandler.GetPreSocksItem: пароль и случайный порт для цепочки TUN"
patch_once "$SVC/CoreConfig/V2ray/V2rayInboundService.cs" 'TermitusLocalGuard.ApplyInboundAuth' 's{(            var inbound = BuildInbound\(inboundConf, EInboundProtocol\.socks, true\);\n)}{$1            TermitusLocalGuard.ApplyInboundAuth(inbound.settings); // TER 0.6.5: password on the TUN chain inbound\n}' "V2rayInboundService: пароль на входе цепочки TUN"
patch_once "$SVC/CoreConfig/V2ray/V2rayInboundService.cs" 'random port while armed' 's{inbound\.port = inItem\.LocalPort \+ \(int\)protocol;}{inbound.port = protocol == EInboundProtocol.socks ? AppManager.Instance.GetLocalPort(protocol) : inItem.LocalPort + (int)protocol; // TER 0.6.5: random port while armed}' "V2rayInboundService: порт входа через GetLocalPort"
patch_once "$SVC/CoreConfig/V2ray/V2rayStatisticService.cs" 'TermitusLocalGuard.IsArmed' 's{(            _coreConfig\.metrics = metricsObj;)}{            if (!TermitusLocalGuard.IsArmed) // TER 0.6.5: no metrics listener in TUN mode (speed comes from sing-box)\n            {\n    $1\n            }}' "V2rayStatisticService: без metrics в режиме TUN"
patch_once "$ROOT/ServiceLib/Models/CoreConfigs/SingboxConfig.cs" 'public string? secret' 's{(public class Clash_Api4Sbox\n\{\n    public string\? external_controller \{ get; set; \}\n)}{$1    public string? secret { get; set; }\n}' "SingboxConfig: secret у clash_api"
patch_once "$SVC/CoreConfig/Singbox/SingboxStatisticService.cs" 'TermitusLocalGuard.ClashSecret' 's{(external_controller = \$"\{Global\.Loopback\}:\{AppManager\.Instance\.StatePort2\}",\n)}{$1                secret = TermitusLocalGuard.ClashSecret, // TER 0.6.5\n}' "SingboxStatisticService: secret для clash_api"
patch_once "$SVC/Statistics/StatisticsSingboxService.cs" 'ClashWsQuery' 's{/traffic";}{/traffic" + TermitusLocalGuard.ClashWsQuery; // TER 0.6.5}' "StatisticsSingboxService: токен для websocket"
patch_once "$ROOT/ServiceLib/Helper/HttpClientHelper.cs" 'TermitusClashAuthHandler' 's{new HttpClient\(handler\)}{new HttpClient(new ServiceLib.Services.TermitusClashAuthHandler(handler))}' "HttpClientHelper: Bearer для clash API"
patch_once "$AMG" 'D-5: random per-run base' 's{return (?:localPort \+ \(int\)protocol|protocol == EInboundProtocol\.socks \? ServiceLib\.Services\.TermitusLocalGuard\.EffectivePort\(localPort\) : localPort \+ \(int\)protocol);(?: // TER 0\.6\.5)?}{return ServiceLib.Services.TermitusLocalGuard.EffectivePort(localPort) + (int)protocol; // TER 0.6.5 (D-5: random per-run base in every mode)}' "AppManager.GetLocalPort: случайный порт цепочки TUN"
patch_once "$AMG" 'TermitusLocalGuard.EphemeralPort();' 's{_statePort \?\?= Utils\.GetFreePort\(GetLocalPort\(EInboundProtocol\.api\)\);}{_statePort ??= ServiceLib.Services.TermitusLocalGuard.EphemeralPort(); // TER 0.6.5: not a fixed port}' "AppManager.StatePort: случайный порт"
patch_once "$AMG" 'EphemeralPort(StatePort)' 's{_statePort2 \?\?= Utils\.GetFreePort\(GetLocalPort\(EInboundProtocol\.api2\)\);\n            return _statePort2\.Value \+ \(_config\.TunModeItem\.EnableTun \? 1 : 0\);}{_statePort2 ??= ServiceLib.Services.TermitusLocalGuard.EphemeralPort(StatePort); // TER 0.6.5\n            return _statePort2.Value;}' "AppManager.StatePort2: случайный порт"
patch_once "$ROOT/ServiceLib/Handler/SysProxy/SysProxyHandler.cs" 'TermitusLocalGuard.IsArmed' 's{(            type = ESysProxyType\.ForcedClear;\n        \}\n)}{$1        // TER 0.6.5: in TUN mode the local chain port carries a password (TermitusLocalGuard); the OS proxy cannot pass it\n        // (macOS asked every app for a "proxy password"). TUN already carries all traffic, so the system proxy is cleared.\n        if (ServiceLib.Services.TermitusLocalGuard.IsArmed && type == ESysProxyType.ForcedChange)\n        {\n            type = ESysProxyType.ForcedClear;\n        }\n}' "SysProxyHandler: в режиме TUN системный прокси не ставится на порт с паролем"
patch_once "$ROOT/ServiceLib/Handler/ConnectionHandler.cs" 'TermitusLocalGuard.Proxy' 's{new WebProxy\(\$"socks5://\{Global\.Loopback\}:\{port\}"\)}{ServiceLib.Services.TermitusLocalGuard.Proxy(port)}' "ConnectionHandler: SOCKS-прокси с паролем"
patch_once "$SVC/DownloadService.cs" 'TermitusLocalGuard.Proxy' 's{new WebProxy\(\$"socks5://\{Global\.Loopback\}:\{port\}"\)}{ServiceLib.Services.TermitusLocalGuard.Proxy(port)}' "DownloadService: SOCKS-прокси с паролем"

# ---- TER 0.3: security & reliability (SECURITY.md #2-#4, CHANGES.md 0.3.0) ----

# CoreManager: let the TER connection guard see whether the core process is alive.
if [ -f "$CM" ] && ! grep -q "TermitusCoreAlive" "$CM"; then
  backup "$CM"
  TER_INS="$(cat <<'EOF'
    /// <summary>
    /// TER connection guard: null = no core was started, false = the main core
    /// (or its TUN pre-core) has exited, true = running.
    /// </summary>
    public bool? TermitusCoreAlive()
    {
        var main = _processService;
        if (main == null)
        {
            return null;
        }
        try
        {
            if (main.HasExited)
            {
                return false;
            }
            var pre = _processPreService;
            return pre == null || !pre.HasExited;
        }
        catch
        {
            return false;
        }
    }

EOF
)" perl -0777 -pi -e 's{\n(    #region Private\n)}{\n$ENV{TER_INS}\n\n$1}' "$CM"
  grep -q "public bool? TermitusCoreAlive()" "$CM" || { echo "ОШИБКА: не удалось пропатчить CoreManager (TermitusCoreAlive)"; exit 1; }
  note "CoreManager: TermitusCoreAlive() для авто-переподключения/kill switch"
fi

# TER: acknowledge a cutover only for the process owner that really started.
# Reload can be queued or config generation can fail while the old core stays alive.
python3 - "$CM" <<'PYCORE'
from pathlib import Path
import sys
p = Path(sys.argv[1])
s = p.read_text()
if 'TermitusCoreRunFor' not in s:
    anchor = '    private const string _tag = "CoreHandler";'
    assert s.count(anchor) == 1
    s = s.replace(anchor, anchor + '\n    private readonly TermitusCoreRun _termitusRunningCore = new();\n\n'
        '    public long? TermitusCoreRunFor(string indexId) => _termitusRunningCore.Capture(indexId, TermitusCoreAlive());\n'
        '    public bool TermitusCoreRunMatches(string indexId, long generation)\n'
        '        => _termitusRunningCore.Matches(indexId, generation, TermitusCoreAlive());')
    anchor = '        var node = mainContext.Node;'
    assert s.count(anchor) == 1
    s = s.replace(anchor, anchor + '\n        var termitusStartedNodeId = node.IndexId; // capture resolved context, never mutable config.IndexId')
    anchor = '        await CoreStartPreService(preContext);'
    assert s.count(anchor) == 1
    s = s.replace(anchor, anchor + '\n        _termitusRunningCore.Started(termitusStartedNodeId, TermitusCoreAlive() == true\n'
        '            && (preContext == null || _processPreService != null));')
    anchor = '    public async Task CoreStop()\n    {'
    assert s.count(anchor) == 1
    s = s.replace(anchor, anchor + '\n        _termitusRunningCore.Stopped(); // invalidate proof before any asynchronous shutdown')
    p.write_text(s)
assert s.count('_termitusRunningCore.Started(') == 1
assert s.count('_termitusRunningCore.Stopped(') == 1 or '// TER confirmed stop contract' in s
PYCORE

# ---- TER 0.6.4: macOS TUN core through the OS authorization dialog (TermitusMacCore) ----
# ProcessService: members virtual + a protected ctor, so TermitusMacProcess (a root core we only
# watch by pid) can stand in for a child process inside CoreManager.
PS="$ROOT/ServiceLib/Services/ProcessService.cs"
if [ -f "$PS" ] && ! grep -q "protected ProcessService()" "$PS"; then
  backup "$PS"
  perl -0777 -pi -e 's{public int Id => _process\.Id;}{public virtual int Id => _process.Id;}; s{public bool HasExited => _process\.HasExited;}{public virtual bool HasExited => _process.HasExited;\n\n    // TER 0.6.4: for TermitusMacProcess (no child process behind it)\n    protected ProcessService()\n    {\n        _process = null!;\n    }}; s{public async Task StopAsync\(\)}{public virtual async Task StopAsync()}; s{    public void Dispose\(\)}{    public virtual void Dispose()}' "$PS"
  { grep -q "protected ProcessService()" "$PS" && grep -q "public virtual async Task StopAsync()" "$PS" \
    && grep -q "public virtual void Dispose()" "$PS" && grep -q "public virtual bool HasExited" "$PS" && grep -q "public virtual int Id" "$PS"; } \
    || { echo "ОШИБКА: не удалось пропатчить ProcessService"; exit 1; }
  note "ProcessService: virtual-члены для TermitusMacProcess"
fi
# BEGIN TER PROCESS STOP
# Stop may succeed only after exit of the same tracked Process is confirmed.
PS_STOP="$ROOT/ServiceLib/Services/ProcessService.cs"
backup "$PS_STOP"
python3 - "$PS_STOP" <<'PYSTOP'
from pathlib import Path
import sys
p = Path(sys.argv[1])
s = p.read_text()
a = s.index('    public virtual async Task StopAsync()')
b = s.index('    private void RegisterEventHandlers()', a)
method = s[a:b]
if 'TER tracked process exit confirmation' not in method:
    if method.count('await Task.Delay(100);') != 1 or method.count('_process.Kill(true);') != 1:
        raise SystemExit('ERROR: ProcessService.StopAsync upstream anchors changed')
    replacement = '''    public virtual async Task StopAsync()
    {
        if (_process.HasExited) return;
        if (_process.StartInfo.RedirectStandardOutput)
        {
            try { _process.CancelOutputRead(); } catch { }
            try { _process.CancelErrorRead(); } catch { }
        }
        // Preserve the existing targeted tree/plain Kill attempts, including exit races.
        try { if (Utils.IsNonWindows()) _process.Kill(true); } catch { }
        try { _process.Kill(); } catch { }

        // TER tracked process exit confirmation: a signal request is not an exit receipt.
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await _process.WaitForExitAsync(wait.Token); }
        catch (OperationCanceledException)
        {
            // Redirected output may remain open after the tracked process exited.
            if (!_process.HasExited) throw new TimeoutException("Tracked core exit was not confirmed.");
        }
        if (!_process.HasExited) throw new InvalidOperationException("Tracked core exit was not confirmed.");
    }

'''
    p.write_text(s[:a] + replacement + s[b:])
PYSTOP
# END TER PROCESS STOP

# CoreAdminManager: on macOS start / stop the core through TermitusMacCore; Linux keeps upstream's sudo path.
CA="$ROOT/ServiceLib/Manager/CoreAdminManager.cs"
if [ -f "$CA" ] && ! grep -q "TermitusMacCore" "$CA"; then
  backup "$CA"
  perl -0777 -pi -e 's{(public async Task<ProcessService\?> RunProcessAsLinuxSudo\(string fileName, CoreInfo coreInfo, string configPath\)\n    \{\n)}{$1        if (Utils.IsMacOS())\n        {\n            return await TermitusMacCore.StartAsync(fileName, coreInfo, configPath, _updateFunc); // TER 0.6.4\n        }\n\n}; s{(public async Task KillProcessAsLinuxSudo\(\)\n    \{\n)}{$1        if (Utils.IsMacOS())\n        {\n            await TermitusMacCore.StopAsync(); // TER 0.6.4\n            _linuxSudoPid = -1;\n            return;\n        }\n\n}' "$CA"
  [ "$(grep -c "TermitusMacCore" "$CA")" = "2" ] || { echo "ОШИБКА: не удалось пропатчить CoreAdminManager"; exit 1; }
  note "CoreAdminManager: macOS-ядро через системное окно авторизации"
fi

# sing-box TUN: route IPv6 into the tunnel whenever the host has a global IPv6
# address. Upstream adds the tun's IPv6 address (and so the ::/0 route) only when
# EnableIPv6Address is on (default off) -> IPv6 went around the tunnel. Same rule
# upstream already uses for the Xray TUN (autoSystemRoutingTable, HasGlobalIPv6Address).
SBI="$ROOT/ServiceLib/Services/CoreConfig/Singbox/SingboxInboundService.cs"
if [ -f "$SBI" ] && ! grep -q "TER: IPv6 leak" "$SBI"; then
  backup "$SBI"
  perl -0777 -pi -e 's{if \(_config\.TunModeItem\.EnableIPv6Address == true\)}{if (_config.TunModeItem.EnableIPv6Address == true || context.HasGlobalIPv6Address) // TER: IPv6 leak fix}' "$SBI"
  grep -q "TER: IPv6 leak" "$SBI" || { echo "ОШИБКА: не удалось пропатчить SingboxInboundService"; exit 1; }
  note "sing-box TUN: IPv6 в туннель при наличии глобального IPv6 (без утечки мимо VPN)"
fi

# Program.cs (macOS/Linux): keep the single-instance mutex referenced (a discarded
# Mutex can be finalized, releasing the lock) and, on a second launch, ask the
# running instance to show its window instead of exiting silently.
PRG="$ROOT/v2rayN.Desktop/Program.cs"
if [ -f "$PRG" ]; then
  backup "$PRG"; cp "$PRG.bak" "$PRG"
  perl -0777 -pi -e 's{(    public static EventWaitHandle ProgramStarted;\n)}{$1    private static Mutex? _termitusInstanceMutex; // TER: keep referenced\n}' "$PRG"
  perl -0777 -pi -e 's#_ = new Mutex\(true, "v2rayN", out var bOnlyOneInstance\);\n(\s*)if \(!bOnlyOneInstance\)\n(\s*)\{\n#_termitusInstanceMutex = new Mutex(true, ServiceLib.Services.TermitusTestHooks.MutexName, out var bOnlyOneInstance);\n${1}if (!bOnlyOneInstance)\n${2}\{\n${2}    TermitusInstanceSignal.OnSecondLaunch(); // TER: show the running window\n#' "$PRG"
  grep -q "TermitusInstanceSignal.OnSecondLaunch" "$PRG" && grep -q "_termitusInstanceMutex = new Mutex(true, ServiceLib.Services.TermitusTestHooks.MutexName" "$PRG" || { echo "ОШИБКА: Program.cs не пропатчен"; exit 1; }
  note "Program.cs: второй запуск показывает окно работающего TER"
fi

# MainWindow.axaml.cs (macOS/Linux): listen for "show" from a second launch.
# (MWC was restored from .bak above, so this line is re-added on every run.)
if [ -f "$MWC" ]; then
  perl -0777 -pi -e 's{(            menuAddServerViaScan\.IsVisible = false;\n)}{$1            TermitusInstanceSignal.Listen(this); // TER\n}' "$MWC"
  grep -q "TermitusInstanceSignal.Listen(this)" "$MWC" || { echo "ОШИБКА: MainWindow.axaml.cs (Listen) не пропатчен"; exit 1; }
  note "MainWindow.axaml.cs: приём сигнала «показать окно» от второго запуска"
fi

# ---- TER 0.4: account page ----

# DownloadService.DownloadStringAsync: upstream reads the subscription with
# GetStringAsync and drops the response headers. Read the response ourselves and
# hand it to TermitusAccount, which keeps Subscription-Userinfo / Profile-Title
# when (and only when) the URL is one of the user's subscriptions. No extra request.
DLS="$ROOT/ServiceLib/Services/DownloadService.cs"
if [ -f "$DLS" ]; then
  backup "$DLS"; cp "$DLS.bak" "$DLS"
  perl -0777 -pi -e 's{            return await client\.GetStringAsync\(url, linkedCts\.Token\);\n}{            // TER: keep the response headers (Subscription-Userinfo) for the account page.\n            using var terResponse = await client.GetAsync(url, linkedCts.Token);\n            terResponse.EnsureSuccessStatusCode();\n            var terBody = await terResponse.Content.ReadAsStringAsync(linkedCts.Token);\n            await TermitusAccount.OnDownloadedAsync(url, terResponse);\n            return terBody;\n}' "$DLS"
  grep -q "TermitusAccount.OnDownloadedAsync(url, terResponse)" "$DLS" || { echo "ОШИБКА: DownloadService.cs не пропатчен"; exit 1; }
  note "DownloadService: заголовок Subscription-Userinfo -> страница «Аккаунт»"
fi

# ---- TER Future: opaque native surfaces, no full-window blur ----
# The native shell and the advanced (upstream) UI use opaque themed surfaces.
if [ -f "$MWX" ]; then
  perl -0777 -pi -e 's{(    Icon="/Assets/NotifyIcon1\.ico"\n)}{$1    Background="Transparent"\n    TransparencyLevelHint="None"\n}' "$MWX"
  perl -0777 -pi -e 's{<DockPanel x:Name="dockTermAdvanced" IsVisible="False">}{<DockPanel x:Name="dockTermAdvanced" Background="{DynamicResource TermBg}" IsVisible="False">}' "$MWX"
  grep -q 'TransparencyLevelHint="None"' "$MWX" && grep -q 'dockTermAdvanced" Background' "$MWX" || { echo "ОШИБКА: MainWindow.axaml (blur) не пропатчен"; exit 1; }
  note "MainWindow.axaml: непрозрачные поверхности TER Future без фонового blur"
fi

# ---- TER 0.5: macOS menu-bar item owned by TER (popover on left click, short menu on right click) ----
# Avalonia's TrayIcon opens its menu on ANY click on macOS, so on macOS the upstream TrayIcon is hidden
# and TermitusTray (NSStatusItem) takes over; Windows/Linux keep the upstream tray.
APPCS="$ROOT/v2rayN.Desktop/App.axaml.cs"
if [ -f "$APPCS" ]; then
  backup "$APPCS"; cp "$APPCS.bak" "$APPCS"
  perl -0777 -pi -e 's{(            desktop\.MainWindow = mainWindow;\n)}{$1\n            if (OperatingSystem.IsMacOS())\n            {\n                // TER: macOS menu-bar item is TermitusTray (NSStatusItem); hide the upstream TrayIcon.\n                foreach (var ti in TrayIcon.GetIcons(this) ?? [])\n                {\n                    ti.IsVisible = false;\n                }\n            }\n}' "$APPCS"
  grep -q 'ti.IsVisible = false' "$APPCS" || { echo "ОШИБКА: App.axaml.cs не пропатчен"; exit 1; }
  note "App.axaml.cs: на macOS стандартный TrayIcon скрыт (значок в строке меню — TermitusTray)"
  # 0.6.5: an unhandled exception leaves ONE redacted local crash file; the next launch asks the user (consent, Android-style)
  perl -0777 -pi -e 's{(Logging\.SaveLog\("CurrentDomain_UnhandledException", \(Exception\)e\.ExceptionObject\);\n)}{$1            ServiceLib.Services.TermitusCrash.Write((Exception)e.ExceptionObject); // TER 0.6.5\n}; s{(        TaskScheduler\.UnobservedTaskException \+= TaskScheduler_UnobservedTaskException;\n)}{$1        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, ev) => ServiceLib.Services.TermitusCrash.Write(ev.Exception); // TER 0.6.5\n}' "$APPCS"
  [ "$(grep -c 'TermitusCrash.Write' "$APPCS")" = "2" ] || { echo "ОШИБКА: App.axaml.cs (отчёт о сбое) не пропатчен"; exit 1; }
  note "App.axaml.cs: необработанное исключение -> локальный файл отчёта (спросим при следующем запуске)"
fi
if [ -f "$MWC" ]; then
  perl -0777 -pi -e 's{(            contentTermitusHome\.Content = _termitusHomeVm;\n)}{$1            TermitusTray.Start(this, _termitusHomeVm); // TER 0.5: macOS menu-bar item\n}' "$MWC"
  grep -q 'TermitusTray.Start(this, _termitusHomeVm)' "$MWC" || { echo "ОШИБКА: MainWindow.axaml.cs (tray) не пропатчен"; exit 1; }
  note "MainWindow.axaml.cs: запуск значка в строке меню"
fi

# ---- TER 0.6.5 security review D-4: the subscription link lives in the macOS Keychain / Windows DPAPI, not in guiNDB.db ----
# SubItem.Url becomes a property over a stored reference (column "Url" keeps only the reference), the one SQL query on Url is done in memory,
# and AppManager migrates the plain links already in the database (+ VACUUM) right after the tables exist.
SUBM="$ROOT/ServiceLib/Models/Entities/SubItem.cs"
patch_once "$SUBM" 'TermitusSecretStore' 's{    public string Url \{ get; set; \}\n}{    /// <summary>TER 0.6.5 (D-4): what is stored in the database (a Keychain / DPAPI reference, never the link itself).</summary>\n    [Column("Url")]\n    public string UrlStored { get; set; }\n\n    /// <summary>The real subscription link (resolved from the secret store).</summary>\n    [Ignore]\n    [System.Text.Json.Serialization.JsonIgnore]\n    public string Url\n    {\n        get => ServiceLib.Services.TermitusSecretStore.Reveal(UrlStored)!;\n        set => UrlStored = ServiceLib.Services.TermitusSecretStore.Conceal(UrlStored, value)!;\n    }\n}' "SubItem.Url: ссылка подписки в Keychain / DPAPI (D-4)"
patch_once "$CH" 'ToListAsync()).Count(e => e.Url == url)' 's{await SQLiteHelper\.Instance\.TableAsync<SubItem>\(\)\.CountAsync\(e => e\.Url == url\);}{(await SQLiteHelper.Instance.TableAsync<SubItem>().ToListAsync()).Count(e => e.Url == url); // TER 0.6.5 (D-4): Url is not a column}' "ConfigHandler.AddSubItem: сравнение ссылок в памяти"
patch_once "$AMG" 'TermitusSecretStore.MigrateSubItems' 's{(        SQLiteHelper\.Instance\.CreateTable<ProfileGroupItem>\(\);\n#pragma warning restore CS0618\n)}{$1        ServiceLib.Services.TermitusSecretStore.MigrateSubItems(); // TER 0.6.5 (D-4)\n}' "AppManager.InitApp: ссылки подписок уходят из базы в Keychain / DPAPI"

# ---- TER 0.6.5 security review D-2: an elevated Windows TER runs the cores from a protected copy (TermitusWinHarden) ----
# RunProcess: the core exe (+ wintun.dll / libcronet.dll) is copied to %ProgramData%\TeRMiTuS\core and verified against the hashes compiled
# into the app; RunProcessNormal: the config comes from a sanitised copy in the protected work folder and the core runs there.
# All of it is a no-op unless the process is elevated on Windows.
if [ -f "$CM" ] && ! grep -q "TermitusWinHarden.CoreFor" "$CM"; then
  backup "$CM"
  perl -0777 -pi -e 's{(        var fileName = CoreInfoManager\.Instance\.GetCoreExecFile\(coreInfo, out var msg\);\n        if \(fileName\.IsNullOrEmpty\(\)\)\n        \{\n            await UpdateFunc\(false, msg\);\n            return null;\n        \}\n)}{$1        fileName = ServiceLib.Services.TermitusWinHarden.CoreFor(fileName)!; // TER 0.6.5 (D-2): elevated Windows runs a verified protected copy\n        if (fileName.IsNullOrEmpty())\n        {\n            await UpdateFunc(false, ResUI.FailedToRunCore);\n            return null;\n        }\n}' "$CM"
  perl -0777 -pi -e 's{coreInfo\.AbsolutePath \? Utils\.GetBinConfigPath\(configPath\)\.AppendQuotes\(\) : configPath}{ServiceLib.Services.TermitusWinHarden.ConfigArg(coreInfo.AbsolutePath, configPath)}g; s{(arguments: string\.Format\(coreInfo\.Arguments, [^\n]*\),\n            workingDirectory: )Utils\.GetBinConfigPath\(\),}{$1ServiceLib.Services.TermitusWinHarden.WorkDir(),}' "$CM"
  [ "$(grep -c "TermitusWinHarden" "$CM")" = "4" ] || { echo "ОШИБКА: CoreManager (защита ядер Windows) не пропатчен: $(grep -c TermitusWinHarden "$CM") вместо 4"; exit 1; }
  note "CoreManager: на Windows с правами администратора ядра и конфиг берутся из защищённой копии (D-2)"
fi

# The elevated Xray process runs from ProgramData, not its installation path.
# TUN must bypass that exact trusted copy too, otherwise it captures its own outbound.
SBR="$ROOT/ServiceLib/Services/CoreConfig/Singbox/SingboxRoutingService.cs"
if [ -f "$SBR" ] && ! grep -q "TermitusWinHarden.CoreBypassPaths" "$SBR"; then
  backup "$SBR"
  perl -0777 -pi -e 's{directExeSet\.Add\(exePath\);}{directExeSet.UnionWith(ServiceLib.Services.TermitusWinHarden.CoreBypassPaths(exePath, protectedExecution ?? ServiceLib.Services.TermitusWinHarden.Active));}' "$SBR"
  # Private argument is a pure config-generation seam, never a user/runtime setting.
  perl -0777 -pi -e 's{private void GenRouting\(\)}{private void GenRouting(bool? protectedExecution = null)}; s{var lstDirectExe = BuildRoutingDirectExe\(\);}{var lstDirectExe = BuildRoutingDirectExe(protectedExecution);}; s{private List<string> BuildRoutingDirectExe\(\)}{private List<string> BuildRoutingDirectExe(bool? protectedExecution = null)}' "$SBR"
  grep -q "TermitusWinHarden.CoreBypassPaths" "$SBR" || { echo "ERROR: Windows protected-core TUN bypass anchor missing"; exit 1; }
fi

# ---- TER 0.6.5: Windows tray icon is owned by TermitusTrayWin (state icon + tooltip) ----
# Upstream's StatusBarView.RefreshIcon re-skins the tray icon by system-proxy type on every change and would
# overwrite TER's icon; on Windows only the window icon is refreshed there.
SBV="$ROOT/v2rayN.Desktop/Views/StatusBarView.axaml.cs"
if [ -f "$SBV" ]; then
  backup "$SBV"; cp "$SBV.bak" "$SBV"
  perl -0777 -pi -e 's{            iconslist\[0\]\.Icon = desktop\.MainWindow\.Icon;\n}{            if (!OperatingSystem.IsWindows())\n            {\n                iconslist[0].Icon = desktop.MainWindow.Icon; // TER: on Windows the tray icon is TermitusTrayWin\n            }\n}' "$SBV"
  grep -q 'OperatingSystem.IsWindows()' "$SBV" || { echo "ОШИБКА: StatusBarView.axaml.cs (трей Windows) не пропатчен"; exit 1; }
  note "StatusBarView.axaml.cs: на Windows значок трея не перекрашивается upstream-кодом"
fi

# ---- TER 0.6.5: Windows auto-update helper mode (TER.exe --ter-apply-update "<appDir>" <oldPid>) ----
# Must run before the single-instance handle and before any UI/config, so it is the first line of Main.
PRG="$ROOT/v2rayN.Desktop/Program.cs"
if [ -f "$PRG" ]; then
  # applied on top of the Program.cs patch above (no restore from .bak here); idempotent via the grep guard
  grep -q 'TermitusWinUpdate.TryRunFromArgs' "$PRG" || perl -0777 -pi -e 's{(    public static void Main\(string\[\] args\)\n    \{\n)}{$1        if (ServiceLib.Services.TermitusWinUpdate.TryRunFromArgs(args)) // TER 0.6.5: Windows update helper, no UI\n        {\n            return;\n        }\n\n}' "$PRG"
  grep -q 'TermitusWinUpdate.TryRunFromArgs' "$PRG" || { echo "ОШИБКА: Program.cs (обновление Windows) не пропатчен"; exit 1; }
  # D-2: pin the DLL search path before anything else loads a library (System32 + application folder only)
  grep -q 'TermitusWinHarden.PinDllSearchPath' "$PRG" || perl -0777 -pi -e 's{(    public static void Main\(string\[\] args\)\n    \{\n)}{$1        ServiceLib.Services.TermitusWinHarden.PinDllSearchPath(); // TER 0.6.5 (D-2): no PATH / current-dir DLL planting\n}' "$PRG"
  grep -q 'TermitusWinHarden.PinDllSearchPath' "$PRG" || { echo "ОШИБКА: Program.cs (DLL search path) не пропатчен"; exit 1; }
  # Preserve the existing same-path second-launch event before registering the
  # per-user presence guard. Explicit upstream UAC restart remains permitted.
  perl -0777 -pi -e 's{        if \(!ServiceLib.Services.TermitusWinInstallGate.RegisterApp\(\)\) return; // TER: serialized with installer/update\n\n}{}' "$PRG"
  grep -q 'TermitusWinInstallGate.RegisterApp(rebootas)' "$PRG" || perl -0777 -pi -e 's{(if \(!rebootas && !bCreatedNew\)\n\s*\{\n\s*ProgramStarted.Set\(\);\n\s*return false;\n\s*\})}{$1\n            if (!ServiceLib.Services.TermitusWinInstallGate.RegisterApp(rebootas)) return false; // TER: serialized install/startup\n}' "$PRG"
  grep -q 'TermitusWinInstallGate.RegisterApp(rebootas)' "$PRG" || { echo "ОШИБКА: Windows install gate missing"; exit 1; }
  note "Program.cs: режим помощника обновления Windows в самом начале Main"
fi

# ---- TER 0.5: local logs are masked (tokens, proxy links, UUIDs, secrets) and kept 3 days ----
LOGF="$ROOT/ServiceLib/Common/Logging.cs"
if [ -f "$LOGF" ]; then
  backup "$LOGF"; cp "$LOGF.bak" "$LOGF"
  perl -0777 -pi -e 's{(        LogManager\.Configuration = config;\n)}{$1        TermitusLogPrivacy.PurgeOldLogs(); // TER 0.5: day logs older than 3 days are deleted\n}' "$LOGF"
  perl -0777 -pi -e 's{(_logger1\.Info\()strContent\);}{$1TermitusLogPrivacy.Mask(strContent));}' "$LOGF"
  perl -0777 -pi -e 's{_logger2\.Debug\(\$"\{strTitle\},\{ex\.Message\}"\);\n        _logger2\.Debug\(ex\.StackTrace\);\n        if \(ex\?\.InnerException != null\)\n        \{\n            _logger2\.Error\(ex\.InnerException\);\n        \}}{_logger2.Debug(TermitusLogPrivacy.Mask(\$"{strTitle},{ex.Message}"));\n        _logger2.Debug(TermitusLogPrivacy.Mask(ex.StackTrace));\n        if (ex?.InnerException != null)\n        \{\n            _logger2.Error(TermitusLogPrivacy.Mask(ex.InnerException.ToString()));\n        \}}' "$LOGF"
  grep -q 'TermitusLogPrivacy.Mask(strContent)' "$LOGF" && grep -q 'TermitusLogPrivacy.PurgeOldLogs' "$LOGF" && grep -q 'Mask(ex.StackTrace)' "$LOGF" || { echo "ОШИБКА: Logging.cs не пропатчен"; exit 1; }
  note "Logging.cs: маскирование токенов/ссылок/UUID/паролей в логах, хранение 3 дня"
fi

# ---- TER 0.5: no user-visible "v2rayN" anywhere ----
# Window title attribute (upstream default; the real title is set at runtime, but
# the first frame and the macOS window list use this one).
if [ -f "$MWX" ]; then
  perl -pi -e 's/Title="v2rayN"/Title="TER"/' "$MWX"
  note "MainWindow.axaml: Title=TER"
fi
# Help menu listed "V2rayN website" (upstream project link) next to the cores' sites.
if [ -f "$MWC" ]; then
  perl -0777 -pi -e 's{(\.Where\(t => t\.CoreType is not ECoreType\.v2fly)}{$1\n                        and not ECoreType.v2rayN // TER: no upstream project link}' "$MWC"
  grep -q "and not ECoreType.v2rayN // TER" "$MWC" || { echo "ОШИБКА: AddHelpMenuItem не пропатчен"; exit 1; }
  note "MainWindow.axaml.cs: из меню «Помощь» убрана ссылка на v2rayN"
fi
# Core-update list: the app row (v2rayN) is never offered (self-update is off).
CIM="$ROOT/ServiceLib/Manager/CoreInfoManager.cs"
if [ -f "$CIM" ]; then
  backup "$CIM"; cp "$CIM.bak" "$CIM"
  perl -0777 -pi -e 's{ECoreType\.v2rayN => !Utils\.IsPackagedInstall\(\),}{ECoreType.v2rayN => false, // TER: app self-update is off}' "$CIM"
  grep -q "ECoreType.v2rayN => false, // TER" "$CIM" || { echo "ОШИБКА: CoreInfoManager не пропатчен"; exit 1; }
  note "CoreInfoManager: строка «v2rayN» не показывается в обновлении ядер"
fi
AMG="$ROOT/ServiceLib/Manager/AppManager.cs"
if [ -f "$AMG" ]; then
  backup "$AMG"; perl -pi -e 's/\$"v2rayN start up \|/\$"TER start up |/' "$AMG"
fi

echo
echo "Готово. Проверь сборку:  cd $ROOT && dotnet build v2rayN.Desktop/v2rayN.Desktop.csproj -c Release"
echo "Откатить всё:  найди *.bak рядом с изменёнными файлами и верни их."

# TER 0.6.8: new first-party subscriptions must opt into the existing scheduler.
if ! grep -q 'TermitusSubscriptionRefresh.DefaultInterval(url)' "$CH"; then
  perl -0777 -pi -e 's{(Id = string.Empty,\n            Url = url)(\n        \};)}{$1,\n            AutoUpdateInterval = TermitusSubscriptionRefresh.DefaultInterval(url)$2}' "$CH"
  grep -q 'TermitusSubscriptionRefresh.DefaultInterval(url)' "$CH" || { echo 'ERROR: subscription interval patch anchor missing'; exit 1; }
fi

# TER 0.6.8: scheduled list refresh must not restart an unchanged active tunnel.
if ! grep -q 'TermitusSubscriptionRefresh.BeginScheduled' "$TM"; then
  perl -0777 -pi -e 's{(        foreach \(var item in lstSubs\)\n        \{\n)}{$1            var activeBefore = await AppManager.Instance.GetProfileItem(_config.IndexId);\n            using var refreshScope = TermitusSubscriptionRefresh.BeginScheduled(activeBefore, _config.IndexId);\n}' "$TM"
  grep -q 'TermitusSubscriptionRefresh.BeginScheduled' "$TM" || { echo 'ERROR: scheduled refresh patch anchor missing'; exit 1; }
fi
MW="$ROOT/ServiceLib/ViewModels/MainWindowViewModel.cs"
if ! grep -q 'TermitusSubscriptionRefresh.KeepScheduledConnection' "$MW"; then
  perl -0777 -pi -e 's~(            // If indexId changed or subIndexId is empty, directly reload\.\n)~            var selectedAfter = await AppManager.Instance.GetProfileItem(_config.IndexId);\n            if (!TermitusSubscriptionRefresh.KeepScheduledConnection(_config.IndexId, selectedAfter))\n            {\n$1~; s~(            if \(_config\.UiItem\.EnableAutoAdjustMainLvColWidth\))~            }\n\n$1~' "$MW"
  grep -q 'TermitusSubscriptionRefresh.KeepScheduledConnection' "$MW" || { echo 'ERROR: active tunnel preservation patch anchor missing'; exit 1; }
fi

# TER: serialize existing refresh paths, record parsed success, preserve the old list on invalid responses.
python3 - "$ROOT" <<'PY'
from pathlib import Path
import sys
root = Path(sys.argv[1])
p = root / 'ServiceLib/Handler/SubscriptionHandler.cs'
s = p.read_text()
if 'TermitusSubscriptionRefresh.UpdateLock' not in s:
    a = s.index('        await updateFunc?.Invoke(false, ResUI.MsgUpdateSubscriptionStart);')
    b = s.index('\n    private static bool IsValidSubscription', a)
    body = s[a:b]
    assert body.endswith('    }\n')
    body = body[:-6]
    s = s[:a] + '        await TermitusSubscriptionRefresh.UpdateLock.WaitAsync();\n        try\n        {\n' + body + '\n        }\n        finally { TermitusSubscriptionRefresh.UpdateLock.Release(); }\n    }\n' + s[b:]
if 'TermitusSubscriptionRefresh.RecordSuccess(id)' not in s:
    anchor = '        // Update completion message\n'
    assert anchor in s
    s = s.replace(anchor, '        if (ret > 0) TermitusSubscriptionRefresh.RecordSuccess(id);\n\n' + anchor)
# TER: feeds contain credentials, including malformed/short bodies and URL-bearing errors.
s = s.replace('var hashCode = $"{item.Remarks}->";', 'var hashCode = "subscription->";')
s = s.replace('Logging.SaveLog("UpdateSubscription", ex);', 'Logging.SaveLog($"UpdateSubscription failed ({ex.GetType().Name})");')
s = s.replace('{ResUI.MsgFailedImportSubscription}: {ex.Message}', '{ResUI.MsgFailedImportSubscription}: {ex.GetType().Name}')
s = s.replace('{args.GetException().Message}', '{ResUI.MsgFailedImportSubscription}')
s = s.replace('            Logging.SaveLog(result);', '            // TER: never log subscription credentials/body.')
s = s.replace('await updateFunc?.Invoke(false, $"{hashCode}{result}");', 'await updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgStartParsingSubscription}");')
assert 'Logging.SaveLog(result)' not in s and '{hashCode}{result}' not in s
assert 'ex.Message' not in s and 'GetException().Message' not in s
p.write_text(s)
# The shared downloader must not disclose URLs through an upstream catch/status log.
p = root / 'ServiceLib/Services/DownloadService.cs'
s = p.read_text()
s = s.replace('Logging.SaveLog(_tag, ex);', 'Logging.SaveLog($"{_tag}: download failed ({ex.GetType().Name})");')
s = s.replace('Logging.SaveLog("StatusCode error: " + url);', 'Logging.SaveLog("Download status error");')
assert 'Logging.SaveLog(_tag, ex)' not in s and '"StatusCode error: " + url' not in s
p.write_text(s)
p = root / 'ServiceLib/Handler/ConfigHandler.cs'
s = p.read_text()
if '// TER: preserve working subscription' not in s:
    a = s.index('        var counter = 0;', s.index('public static async Task<int> AddBatchServers('))
    b = s.index('        //Select active node', a)
    body = s[a:b]
    assert body.startswith('        var counter = 0;\n')
    body = body[len('        var counter = 0;\n'):]
    s = s[:a] + '''        var counter = 0;
        var replacementCompleted = false;
        try
        {
''' + body + '''        replacementCompleted = counter > 0;
        }
        finally
        {
            // TER: preserve working subscription after malformed/failed replacement.
            if (!replacementCompleted && lstOriSub != null)
            {
                await RemoveServersViaSubid(config, subid, true);
                await SQLiteHelper.Instance.InsertAllAsync(lstOriSub);
                if (activeProfile != null) config.IndexId = activeProfile.IndexId;
                await SaveConfig(config);
            }
        }

''' + s[b:]
p.write_text(s)
PY

# Preserve confirmed HTTP RTT samples; custom URL successful responses stay supported.
patch_once "$ROOT/ServiceLib/Handler/ConnectionHandler.cs" 'TermitusRealPing.MeasureAsync' 's{(public static async Task<int> GetRealPingTime\(IWebProxy\? webProxy, CancellationToken cancellationToken = default\)\n    \{).*?(\n    \}\n\n    /// <summary>)}{$1\n        return await ServiceLib.Services.TermitusRealPing.MeasureAsync(AppManager.Instance.Config.SpeedTestItem.SpeedPingTestUrl, webProxy, cancellationToken);$2}s' "ConnectionHandler: confirmed HTTP RTT samples"

# Final coherent stop/quit contract; all earlier supported projections run first.
python3 "$SELF_DIR/termitus/tools/patch_stop_contract.py" "$ROOT"

# First-party installation identity: one normal feed request, no redirect/shared fallback.
python3 - "$ROOT" <<'PY'
import sys
from pathlib import Path
p = Path(sys.argv[1]) / 'ServiceLib/Services/DownloadService.cs'
s = p.read_text()
a = '''    public async Task<string?> TryDownloadString(string url, IWebProxy? webProxy, string userAgent, CancellationToken cancellationToken = default)
    {
'''
b = a + '''        // TER identity-scoped failures must retain old profiles, never retry without identity.
        if (TermitusClientIdentity.MustUseIdentity(url))
            return await DownloadStringAsync(url, webProxy, userAgent, cancellationToken);
'''
if '// TER identity-scoped failures' not in s:
    assert s.count(a) == 1, 'Unknown feed download entry'
    s = s.replace(a, b)
a = 'HttpRequestHeadersHelper.CreateHandler(handler, RequestHeaders)'
b = 'HttpRequestHeadersHelper.CreateHandler(TermitusClientIdentity.Wrap(handler, url), RequestHeaders)'
# Custom headers run first; the inner identity handler replaces the reserved header.
if b not in s:
    assert s.count(a) == 1, 'Unknown feed HTTP handler'
    s = s.replace(a, b)
a = '            terResponse.EnsureSuccessStatusCode();'
b = '            TermitusClientIdentity.ReportDeviceLimit(url, terResponse);\n' + a
if 'TermitusClientIdentity.ReportDeviceLimit(url, terResponse)' not in s:
    assert s.count(a) == 1, 'Unknown feed status check'
    s = s.replace(a, b)
p.write_text(s)
PY

# Explicit enrollment JSON must never be treated as subscription profiles or success headers.
python3 - "$DLS" "$ROOT/ServiceLib/Handler/SubscriptionHandler.cs" <<'PYENROLLMENT'
import pathlib,sys
p=pathlib.Path(sys.argv[1]);s=p.read_text()
a='            TermitusClientIdentity.ReportDeviceLimit(url, terResponse);'
b=a+'\n            await TermitusEnrollment.ThrowIfBlockedAsync(url, terResponse, linkedCts.Token);'
if 'await TermitusEnrollment.ThrowIfBlockedAsync' not in s:
    assert s.count(a)==1,'Unknown enrollment HTTP response boundary'
    s=s.replace(a,b)
p.write_text(s)
p=pathlib.Path(sys.argv[2]);s=p.read_text()
a='                var result = await DownloadAllSubscriptions(config, item, blProxy, downloadHandle);'
b='''                using var terEnrollment = TermitusEnrollment.BeginCapture(item.Url, item.Id);
                var result = await DownloadAllSubscriptions(config, item, blProxy, downloadHandle);
                if (terEnrollment.State is { Terminal: true })
                {
                    // A terminal request is not permission to log out or drop cached profiles.
                    // Stop only this feed's automatic retries; an explicit user refresh remains available.
                    item.AutoUpdateInterval = 0;
                    await ConfigHandler.AddSubItem(config, item);
                }'''
if 'using var terEnrollment = TermitusEnrollment.BeginCapture(item.Url, item.Id);' not in s:
    assert s.count(a)==1,'Unknown enrollment subscription boundary'
    s=s.replace(a,b)
p.write_text(s)
PYENROLLMENT

# Only validated device-feed handoffs stage parsed rows, then atomically move rows and URL.
python3 - "$ROOT/ServiceLib/Handler/ConfigHandler.cs" "$ROOT/ServiceLib/Helper/SqliteHelper.cs" <<'PYHANDOFF'
import pathlib,sys
p=pathlib.Path(sys.argv[1]);s=p.read_text()
a=s.index('    public static async Task<int> AddBatchServers(Config config, string strData, string subid, bool isSub)')
b=s.index('    #endregion Batch add servers',a)
m=s[a:b]
if 'var terHandoff = isSub' not in m:
    old='        ProfileItem? activeProfile = null;'
    new=old+'\n        var terTargetSubid = subid;\n        var terOriginalIndex = config.IndexId;\n        var terHandoff = isSub ? await TermitusEnrollment.HandoffForAsync(subid) : null;'
    assert m.count(old)==1;m=m.replace(old,new)
    old='\n            await RemoveServersViaSubid(config, subid, true);'
    new='''
            if (terHandoff == null) await RemoveServersViaSubid(config, subid, true);
            else subid = Utils.GetGuid(false); // Local staging group, never another Device/installation.'''
    assert m.count(old)==1;m=m.replace(old,new)
    old='        replacementCompleted = counter > 0;'
    new='''        if (counter > 0 && terHandoff != null)
            await SQLiteHelper.Instance.CommitSubscriptionHandoffAsync(terTargetSubid, terHandoff.SourceUrl, terHandoff.TargetUrl, subid, terHandoff.CanCommit);
        replacementCompleted = counter > 0;'''
    assert m.count(old)==1;m=m.replace(old,new)
    old='''            // TER: preserve working subscription after malformed/failed replacement.
            if (!replacementCompleted && lstOriSub != null)
            {
                await RemoveServersViaSubid(config, subid, true);
                await SQLiteHelper.Instance.InsertAllAsync(lstOriSub);
                if (activeProfile != null) config.IndexId = activeProfile.IndexId;
                await SaveConfig(config);
            }'''
    new='''            if (terHandoff != null)
            {
                if (!replacementCompleted)
                {
                    var stagedRows = await AppManager.Instance.ProfileItems(subid);
                    var selectedStaged = stagedRows.Any(p => p.IndexId == config.IndexId);
                    await RemoveServersViaSubid(config, subid, true);
                    if (selectedStaged) { config.IndexId = terOriginalIndex; await SaveConfig(config); }
                }
                subid = terTargetSubid;
            }
            else
            {
'''+old+'''
            }'''
    assert m.count(old)==1;m=m.replace(old,new)
    old='\n        if (activeProfile != null)'
    new='\n        if (activeProfile != null && (terHandoff == null || config.IndexId == terOriginalIndex))'
    assert m.count(old)==1;m=m.replace(old,new)
    s=s[:a]+m+s[b:]
p.write_text(s)
p=pathlib.Path(sys.argv[2]);s=p.read_text()
old='    public async Task DisposeDbConnectionAsync()'
new='''    public Task CommitSubscriptionHandoffAsync(string subId, string expectedUrl, string targetUrl, string stagedSubId, Func<bool>? canCommit = null)
        => ServiceLib.Services.TermitusSubscriptionHandoff.CommitAsync(_dbAsync, subId, expectedUrl, targetUrl, stagedSubId, canCommit);

'''+old
if 'public Task CommitSubscriptionHandoffAsync' not in s:
    assert s.count(old)==1;s=s.replace(old,new)
p.write_text(s)
PYHANDOFF

# A handoff's temporary group must use the original parser policy, without creating a subscription row.
python3 - "$ROOT/ServiceLib/Handler/ConfigHandler.cs" <<'PYIMPORTPOLICY'
import pathlib,sys
p=pathlib.Path(sys.argv[1]);s=p.read_text()
if 'SubItem? terImportPolicy = null' not in s:
    a=s.index('    public static async Task<int> AddBatchServers(Config config, string strData, string subid, bool isSub)')
    b=s.index('    #endregion Batch add servers',a);m=s[a:b]
    old='        var terHandoff = isSub ? await TermitusEnrollment.HandoffForAsync(subid) : null;'
    assert m.count(old)==1;m=m.replace(old,old+'\n        SubItem? terImportPolicy = null;')
    old='            else subid = Utils.GetGuid(false); // Local staging group, never another Device/installation.'
    new="""            else
            {
                var originalPolicy = await AppManager.Instance.GetSubItem(terTargetSubid)
                    ?? throw new InvalidOperationException("Subscription handoff owner changed");
                subid = Utils.GetGuid(false);
                terImportPolicy = TermitusSubscriptionHandoff.CreateImportPolicy(originalPolicy, subid);
            }"""
    assert m.count(old)==1;m=m.replace(old,new)
    for name,count in [('AddBatchServersCommon',3),('AddBatchServers4Custom',1)]:
        lines=m.splitlines(True);matches=[i for i,line in enumerate(lines) if 'await '+name+'(' in line]
        assert len(matches)==count,'Unknown import parser calls'
        for i in matches:
            assert 'subid, isSub);' in lines[i];lines[i]=lines[i].replace('subid, isSub);','subid, isSub, terImportPolicy);')
        m=''.join(lines)
    s=s[:a]+m+s[b:]
    for name in ['AddBatchServersCommon','AddBatchServers4Custom']:
        old='private static async Task<int> '+name+'(Config config, string strData, string subid, bool isSub)'
        assert s.count(old)==1;s=s.replace(old,old[:-1]+', SubItem? terImportPolicy = null)')
    old='            subFilter = (await AppManager.Instance.GetSubItem(subid))?.Filter ?? "";'
    new='            subFilter = terImportPolicy?.Filter ?? (await AppManager.Instance.GetSubItem(subid))?.Filter ?? "";'
    assert s.count(old)==1;s=s.replace(old,new)
    old='        var subItem = await AppManager.Instance.GetSubItem(subid);'
    new='        var subItem = terImportPolicy ?? await AppManager.Instance.GetSubItem(subid);'
    assert s.count(old)==1;s=s.replace(old,new)
p.write_text(s)
PYIMPORTPOLICY
