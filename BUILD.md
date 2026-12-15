# BUILD.md — собрать и запустить TeRMiTuS Desktop на MacBook (Apple Silicon)

Основа: `v2rayN` 7.25.4, проект `v2rayN.Desktop` (Avalonia), **.NET 10**.
Всё проверено по исходникам upstream на коммите `3666fc5` (2026-10-02).

Словарик: **SDK** — набор для сборки .NET; **publish** — компиляция в готовые файлы;
**runtime identifier (RID)** — для какой платформы собираем (`osx-arm64` = Apple Silicon);
**self-contained** — .NET встроен в приложение, у пользователя ничего ставить не нужно;
**.app** — папка-приложение macOS; **Gatekeeper** — защита macOS, пускающая только
подписанные приложения; **notarization** — проверка Apple, снимающая предупреждение.

---

## 0. Что нужно один раз поставить (на самом Mac)

```bash
# Homebrew (если ещё нет)
/bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"

# .NET 10 SDK (Apple Silicon)
brew install --cask dotnet-sdk          # или: dotnet-sdk@10, если по умолчанию другой
dotnet --version                        # ожидаем 10.x

# Утилиты упаковки .app/.dmg (их использует package-osx.sh)
brew install p7zip wget create-dmg
```

Если `brew install --cask dotnet-sdk` ставит не ту мажорную версию — скачать .NET 10 SDK
(arm64, .pkg) со страницы https://dotnet.microsoft.com/download/dotnet/10.0 и поставить.

---

## 1. Получить код и применить ребрендинг

```bash
# Наш форк (публичный, см. GPL-COMPLIANCE.md). Для локальной сборки годится и копия upstream:
git clone https://github.com/Zubrail/TER-desktop.git
cd TER-desktop

# Склонировать подмодуль GlobalHotKeys (пустой после обычного clone; нужен решению):
git submodule update --init --recursive

# Применить брендинг TeRMiTuS + фичи v1 к исходникам. Идемпотентно (делает *.bak).
bash apply-changes.sh ./upstream       # путь к склонированному v2rayN
```

**Что делает `apply-changes.sh` в этой версии (v1):**
1–4. Ребрендинг: `AppName`/`AutoRunName`/папка данных → `TeRMiTuS`; строки `v2rayN`→`TeRMiTuS`
   в `ResUI*.resx` и `Views/*.axaml`; `package-osx.sh` — bundle id `online.termitus.desktop`,
   имя `.app` = `TeRMiTuS.app` (исполняемый файл остаётся `v2rayN` = `AssemblyName`).
5. **Иконки:** ставит готовые `termitus/overlay/icons/*` (сгенерированы из `d_icon_512.svg`):
   `v2rayN.icns` (16–1024, retina), `v2rayN.png`, `Assets/v2rayN.ico` (Windows),
   перекрашенные `Assets/NotifyIcon1..4.ico` (серый=выкл, мятный=подключено).
   Если готовых нет, но есть `rsvg-convert`+`iconutil` — генерирует на месте.
6. **Фичи:** копирует в `upstream` новый упрощённый экран D и логику:
   `ServiceLib/ViewModels/TermitusHomeViewModel.cs`, `ServiceLib/Services/TermitusLocale.cs`
   и `TermitusSecurity.cs`, `v2rayN.Desktop/Views/TermitusHomeView.axaml(.cs)`,
   `v2rayN.Desktop/Assets/TermitusTheme.axaml`.
7. **Интеграция** (точечные идемпотентные правки): `App.axaml` подключает тему TeRMiTuS;
   `SimpleViewLocator.cs` регистрирует домашний экран; `MainWindow.axaml(.cs)` показывает
   домашний экран-оверлей по умолчанию и кнопку «Главная»/«Для опытных» для переключения
   на полный интерфейс v2rayN.

Источники всех фич лежат в репозитории форка под `termitus/overlay/` (это и есть наш
публикуемый по GPL дельта-код); `apply-changes.sh` раскладывает их на чистый clone v2rayN.
Полный список изменённых файлов — в `CHANGES.md`.

Папка решения: `upstream/v2rayN/v2rayN.sln`. Нас интересует проект
`upstream/v2rayN/v2rayN.Desktop` (кросс-платформенный Avalonia; проект `v2rayN/v2rayN`
— это Windows-only WPF, его на Mac НЕ собираем).

---

## 2. Restore + Build (проверка, что всё компилируется)

```bash
cd upstream/v2rayN
dotnet restore v2rayN.Desktop/v2rayN.Desktop.csproj
dotnet build   v2rayN.Desktop/v2rayN.Desktop.csproj -c Release
```

`restore` подтянет Avalonia, ReactiveUI, Semi.Avalonia и пр. (объявлены в
`Directory.Packages.props`). Если `restore` падает по сети — повторить; NuGet кеширует.

---

## 3. Publish под Apple Silicon

```bash
cd upstream/v2rayN        # тут лежит v2rayN.sln

OUT=bin/termitus/osx-arm64
dotnet publish v2rayN.Desktop/v2rayN.Desktop.csproj \
  -c Release \
  -r osx-arm64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -o "$OUT"
```

Для Intel-Mac — повторить с `-r osx-x64` (и, при желании, склеить в universal через
`lipo`, но для своего MacBook достаточно `osx-arm64`).

На выходе в `$OUT` — исполняемый `v2rayN` (имя из `AssemblyName`; после ребрендинга при
желании `TeRMiTuS`, см. BRANDING.md), `*.icns`, `*.png` и зависимости.

---

## 4. Положить ядра (Xray + sing-box) и собрать .app + .dmg

v2rayN не хранит ядра в репозитории — они скачиваются из
`2dust/v2rayN-core-bin`. Это делает штатный `package-osx.sh` (лежит в корне upstream).
Он: качает архив ядер под нужную арку, кладёт их рядом с бинарником, формирует
`*.app/Contents` (Info.plist, иконка) и делает `.dmg` через `create-dmg`.

```bash
cd upstream                      # где лежит package-osx.sh
bash package-osx.sh osx-arm64 "v2rayN/bin/termitus/osx-arm64" "7.25.4-termitus"
#                    ^RID        ^путь к publish-выходу из шага 3   ^строка версии
```

Результат: `v2rayN-Package-osx-arm64/<Имя>.app` и `v2rayN-osx-arm64.dmg`.
> Проверить, что ядро Xray в архиве **≥ 26.1.23** (нужно для пиннинга из нашей подписки).
> Если старше — заменить `xray` в `Contents/MacOS` на свежий релиз XTLS/Xray-core
> (osx-arm64) перед упаковкой. Эту проверку автоматизируем в CI позже.

**Ребрендинг .app** (имя, bundle id, иконка): в `package-osx.sh` правятся поля `Info.plist`
и имя `.app`/`.icns` — это делает `apply-changes.sh` (см. BRANDING.md). После него
`.app` называется `TeRMiTuS.app`, bundle id `online.termitus.desktop`.

---

## 5. Запуск БЕЗ подписи (локально, на своём Mac)

Неподписанное приложение Gatekeeper по умолчанию блокирует («приложение повреждено»/
«не удалось проверить разработчика»). Варианты запуска своей сборки:

```bash
# Снять карантин с собранного .app (самый чистый способ для своей сборки):
xattr -dr com.apple.quarantine "v2rayN-Package-osx-arm64/TeRMiTuS.app"
open "v2rayN-Package-osx-arm64/TeRMiTuS.app"
```

Либо вручную: Finder → правый клик по `.app` → **Открыть** → в диалоге ещё раз «Открыть».
Либо: Системные настройки → «Конфиденциальность и безопасность» → внизу «Всё равно открыть».

**TUN-режим (весь трафик Mac через VPN) требует прав администратора.** v2rayN создаёт
tun-интерфейс и правит маршруты/DNS — при включении запросит пароль (`sudo`). Это
нормально и НЕ требует Apple Network Extension / entitlement, поэтому правило App Store
5.4 здесь не действует (мы не публикуемся в App Store). Если TUN не нужен — работает
режим системного прокси без админ-прав.

---

## 6. Подпись и нотаризация (для раздачи другим — нужен Apple Developer $99/год)

Нужно: аккаунт **Apple Developer Program ($99/год**, физлицу можно; оплата — зарубежной
картой, см. `DECISIONS-desktop.md`), сертификат **Developer ID Application** в Keychain,
app-specific password или App Store Connect API key для нотаризации.

```bash
APP="v2rayN-Package-osx-arm64/TeRMiTuS.app"
IDENT="Developer ID Application: ИМЯ (TEAMID)"

# 6.1 Подписать с hardened runtime (TUN-клиенту нужны некоторые исключения)
codesign --deep --force --options runtime --timestamp \
  --entitlements termitus.entitlements \
  -s "$IDENT" "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"

# 6.2 Собрать .dmg (шаг 4 уже делает; либо заново create-dmg) и нотаризовать
xcrun notarytool submit "TeRMiTuS-osx-arm64.dmg" \
  --apple-id "<apple-id>" --team-id "<TEAMID>" --password "<app-specific-pass>" \
  --wait

# 6.3 Пристегнуть штамп нотаризации к .dmg (чтобы проверялось офлайн)
xcrun stapler staple "TeRMiTuS-osx-arm64.dmg"
spctl -a -t open --context context:primary-signature -v "TeRMiTuS-osx-arm64.dmg"
```

Минимальный `termitus.entitlements` (создать в корне; TUN/клиенту обычно хватает):
```xml
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>com.apple.security.cs.allow-jit</key><true/>
  <key>com.apple.security.cs.allow-unsigned-executable-memory</key><true/>
  <key>com.apple.security.cs.disable-library-validation</key><true/>
</dict></plist>
```
(нужно, потому что бандлятся сторонние бинарники ядер xray/sing-box, не подписанные нашим ID.)

После нотаризации `.dmg` открывается двойным кликом без предупреждений. Всё это
выносится в GitHub Actions (секреты: сертификат .p12, пароль, API key) — но первый раз
удобнее прогнать руками на Mac, чтобы понять шаги.

---

## 7. Частые проблемы
- `dotnet: command not found` → не поставился SDK или не в PATH (перелогиниться / `brew link`).
- `restore` тянет не ту версию .NET → проверить, что активна 10.x: `dotnet --list-sdks`.
- `.app` не запускается, «повреждено» → шаг 5 (`xattr -dr com.apple.quarantine`).
- TUN не поднимается → запускать с правами админа; на sing-box 1.14.0 была регрессия TUN
  на macOS (upstream issue #10108) — при проблеме зафиксировать версию ядра на рабочую.
- Нет ядер в .app → не отработал `package-osx.sh` (нет `wget`/`7z`/сети).

---

## 8. TER 0.1.1+: фактическая сборка на Mac

```bash
# версия — в файле VERSION (одна точка правды)
bash apply-changes.sh ./upstream
cd upstream/v2rayN && dotnet test ServiceLib.Tests && \
  dotnet publish v2rayN.Desktop/v2rayN.Desktop.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o bin/termitus/osx-arm64
cd ../.. && bash package-ter-osx.sh            # -> dist/TER-<VERSION>-osx-arm64.dmg (+.sha256)
```
Нужно один раз: ядра в `cores/x` (Xray) и `cores/s/*` (sing-box); geo-файлы runetfreedom в `cores/rf`
(`geoip.dat`, `geosite.dat`, их `.sha256sum` и `RF_RELEASE` = тег релиза
https://github.com/runetfreedom/russia-v2ray-rules-dat/releases); dmgbuild:
`python3 -m venv .tools/venv && .tools/venv/bin/pip install dmgbuild`. Фон окна .dmg:
`swift termitus/dmg/gen_dmg_background.swift termitus/dmg && tiffutil -cathidpicheck termitus/dmg/dmg-background.png termitus/dmg/dmg-background@2x.png -out termitus/dmg/dmg-background.tiff`.
dotnet build/test/publish внутри песочницы Claude Code зависают — запускать вне её.

## Если приложение «не открывается»
v2rayN/TER пускает только один экземпляр: если старая копия висит скрытой (например, запущена прямо из
смонтированного dmg `/Volumes/TER`), новая при запуске сразу закрывается — в DiagnosticReports будет
`v2rayN-*.ips` с SIGABRT. Проверка: `ps aux | grep -i v2rayN`. Лечение: закрыть старую (иконка в трее → Выход
или `kill <pid>`), отмонтировать dmg, запускать только из /Applications.
**С 0.3:** второй запуск выводит окно уже работающего TER на передний план; если тот не отвечает
(TER ≤ 0.2, зависший процесс или обычный v2rayN — общий mutex), показывается окно «TER уже запущен» с
инструкцией вместо молчаливого выхода (SECURITY.md, раздел «0.3»).

## Тесты (0.3)
```bash
cd upstream/v2rayN
PATH=$HOME/.dotnet:$PATH dotnet build ServiceLib.Tests/ServiceLib.Tests.csproj -c Debug
TESTINGPLATFORM_TELEMETRY_OPTOUT=1 DOTNET_ROOT=$HOME/.dotnet ./ServiceLib.Tests/bin/Debug/net10.0/ServiceLib.Tests
# только тесты TER:
DOTNET_ROOT=$HOME/.dotnet ./ServiceLib.Tests/bin/Debug/net10.0/ServiceLib.Tests --treenode-filter "/*/*/Termitus*/*"
```
Проверка компиляции под Windows с Mac: `dotnet build v2rayN.Desktop/v2rayN.Desktop.csproj -c Release -r win-x64 --self-contained false -o "$TMPDIR/winbuild"`
(WPF-проект `v2rayN/v2rayN.csproj` на Mac не собирается — нет пакета Microsoft.WindowsDesktop.App для osx).

## Живая проверка сборки рядом с работающим TER (0.4.1)
Сборка `bin/Release/net10.0` портативная: данные лежат рядом с бинарником. Скопировать её в отдельную папку и
запустить как **тестовый экземпляр** — он не мешает установленному TER (свой mutex/канал, системный прокси и TUN
не трогает, свои порты 31808+, ссылки не открывает):
```bash
SRC=upstream/v2rayN/v2rayN.Desktop/bin/Release/net10.0; D=$TMPDIR/ter-live
rm -rf "$D" && cp -c -R "$SRC" "$D" && rm -rf "$D"/gui* "$D"/binConfigs
DOTNET_ROOT=$HOME/.dotnet TER_TEST_INSTANCE=live TER_TEST_NO_OPEN=1 TER_PERF=1 \
  TER_TEST_TOUR="wait:3000,dump:start,shot:start,pages:2,login,wait:15000,dump:login,quit" "$D/v2rayN"
grep "TER " "$D"/guiLogs/*.txt; open "$D"/guiLogs/ter-shot-start.png
```
Шаги тура и переменные — `TermitusSelfTest.cs` / `TermitusTestHooks.cs`. `TER_TEST_API_BASE=https://10.255.255.1`
— проверить «нет связи» при входе; `TER_TEST_IMPORT_URL` + шаг `import` — импорт подписки (можно с локального
фейкового сервера). Тур работает только при `TER_TEST_INSTANCE` (в нём есть «Выйти»). Никогда не запускать тур на
`/Applications/TER.app` и не завершать процессы по имени `v2rayN` (убьёте установленный TER) — только по PID.

Профилирование фриза: `TER_PERF=1` пишет `ui-blocked … | jit … gc … | marks …`; глубже —
`dotnet tool install dotnet-trace --tool-path ./tools` и
`./tools/dotnet-trace collect -p <PID> --duration 00:00:00:10 --format Speedscope`.

## 0.6: ключ обновлений, URL исходников, упаковка, живая проверка
```bash
# ОДИН РАЗ (до первого релиза): ключ подписи обновлений. Приватный — вне репозитория (~/.ter-release/, 0600), сделать копию офлайн.
python3 termitus/tools/sign_release.py keygen --patch-app termitus/overlay/ServiceLib/Services/TermitusUpdate.cs
# публичный ключ попал в TermitusUpdateKey.PublicKeyBase64 -> закоммитить это изменение (публичный ключ секретом не является)
echo "https://github.com/<аккаунт>/<репозиторий-исходников>" > termitus/SOURCE_URL   # см. GPL-COMPLIANCE.md; тоже в коммит
bash apply-changes.sh ./upstream && (cd upstream/v2rayN && dotnet publish ... как в п.8) && bash package-ter-osx.sh
```
`package-ter-osx.sh` НЕ соберёт релиз без вшитого ключа и с заглушкой `REPLACE-ME` в `SOURCE_URL` (для тестовых сборок:
`ALLOW_NO_UPDATE_KEY=1 ALLOW_PLACEHOLDER_SOURCE=1 bash package-ter-osx.sh` — такие сборки раздавать нельзя). В .app кладутся
`ter-source-url.txt` и `THIRD-PARTY-NOTICES.txt` (лицензии + версии компонентов).
Выпуск обновления для пользователей (подпись, загрузка, проверка) — `termitus-platform/docs/RUNBOOK.md` «Выпуск обновления TER».

Живая проверка 0.6 против фейкового бэкенда (ничего не ставится в /Applications, системный прокси тест-экземпляр не трогает):
```bash
# сообщение о проблеме + проверка подключения с имитацией «UDP режется» (TER_TEST_PROBE: подстрока имени или tcp/udp = мс, -1 = нет ответа)
termitus/tools/live_fake.sh "wait:3000,import,wait:12000,check,dump2:c,report:connect,report-text:текст,shot:report,report-send,dump2:sent,quit" \
    TER_TEST_PROBE="udp=-1,tcp=150" POST_LOG=$TMPDIR/posts.log
#   SUPPORT_FAIL_FIRST=1 — первая отправка 503 (черновик, «Повторить»); SHUTDOWN_AFTER=22 — сервер пропадает (офлайн)
# обновления: подписанный набор + фейковый сервер + тест-экземпляр
python3 termitus/tools/make_update_fixture.py $TMPDIR/updfix --variant valid     # valid|tampered|same|badhash; печатает APP_DIR и TER_TEST_UPDATE_*
termitus/tools/live_fake.sh "wait:3000,import,wait:8000,update-check,dump2:u,update-now,wait:12000,quit" \
    APP_DIR=... TER_TEST_UPDATE_URL=... TER_TEST_UPDATE_PUBKEY=... TER_TEST_UPDATE_TARGET=... REQ_LOG=$TMPDIR/req.log
```
Шаги тура и переменные — шапка `TermitusSelfTest.cs` и `TermitusTestHooks.cs`.

Живая проверка Account 2.0 (устройства / друзья / оплаты / «Сменить ссылку»), 0.6.3: фейк отвечает на `/subscription/TESTTOKEN/account/*`.
```bash
termitus/tools/live_fake.sh "wait:3000,import,wait:12000,theme:dark,nav:account,wait:3500,scroll-acct:0.45,acc-menu,shot:a1,acc-rename-ask,shot:a2,acc-close,acc-invite,shot:a3,acc-invite-pay,shot:a4,dump3:state,quit" ACCOUNT_MANY=1
#   ACCOUNT_GUEST=1 — все /account/* отвечают 403 («Подпиской управляет её владелец», «Войти заново»: шаг acc-relogin)
#   INVITE_BALANCE=20 — «не хватает баланса» (402) в добавлении устройства;  INVITE_FREE=1 — приглашение без доплаты
#   ACCOUNT_EMPTY=1 — нет оплат и друзей;  ACCOUNT_MANY=1 — 14 оплат («Показать все»)
```
Шаги `acc-*`, `scroll-acct:0..1`, `dump3:LABEL` — шапка `TermitusSelfTest.cs`. Данные грузятся при открытии «Аккаунта» и по «Обновить», по таймеру — никогда.

## 23.11.2026: небольшой кандидат 0.6.9

Добавлены ручное обновление серверов, время успешного получения и сохранение
старого списка при malformed/HTTP ошибке. Используется прежний refresh handler,
расписание и ручные профили сохранены. На изолированном стенде430 unit tests,
реальный Avalonia UI с локальным feed и узкое640×520 окно прошли проверку.
Это не приёмка реального VPN всех операторов. Public0.6.8 не перезаписывать.
Для упаковки взяты уже проверенные изменения signed1374953: подпись точных
core bytes один раз и перенос ресурсов перед финальной strict подписью.
Adhoc не означает Developer ID/notarization; чужие настройки Gatekeeper не менять.

## Security-servicing runtime pin (4 December2026)

`termitus/DOTNET_RUNTIME_VERSION` selects the reviewed .NET runtime bundled by both TER packaging scripts (`RuntimeFrameworkVersion`). It currently pins10.0.15; changing the build host runtime alone does not update a self-contained app. Use official Microsoft metadata/hash verification, rebuild, inspect the produced runtimeconfig, then run artifact/signature/upgrade/native checks. A release-only restore can omit Debug-only packages: restore the Debug configuration before its build rather than changing product code to hide a missing developer-tools package. See SECURITY_REVIEW_20261204.md.

#### 2026-12-05 Windows per-user installer candidate
`installer/README.md` documents the NSIS3.13 wrapper, the reviewed ownership-manifest registration step and consecutive-upgrade cleanup policy. `package-ter-win.sh` now adds an exact-file SHA256 ownership manifest to the ordinary ZIP as well, preserving installer compatibility after in-app whole-folder updates. Build the installer from that ZIP, never from a stale publish folder. This adds StartMenu/Desktop shortcuts and HKCU Apps uninstall registration while preserving the existing separate user profile. The installer remains unsigned until actual signing is configured; compile/archive/PowerShell host fixtures are not native Windows acceptance.

Candidate evidence on 2026-12-05: `TER-0.7.0-win-x64.zip` SHA256 `9f5c74b81db30d721f2bef4fbb3dd935f40f43c8444c5472fad7b4ed8f501523`, 153516341 bytes; `TER-0.7.0-setup-x64.exe` SHA256 `12e8d3ace4b00e7111e31466c19376ec357ecdbce6b404e6dfb63a598596f162`, 111432855 bytes. Product code includes the reviewed idle-Connect ACK and stale-response ownership fixes; installer logic is d27fe8f, smoke harness e92ec4a. All17 extracted installer payload files match the ZIP. Common unit suite460passed, installer ZIP path tests4passed, cross-host PowerShell phase fixtures8passed; Debug desktop build0errors/6existingwarnings. Native freshWindows install/upgrade/uninstall/DPAPI/DPI/UI/VPN gates remain pending; old forgotten-password TER-WinTest VM was deleted by exact owner authorization, and official Microsoft WindowsARM26H2 Russian ISO download is still in progress.

Superseding candidate after SID install/update/startup serialization, duplicate-path guard and shared light refinement (application source4014705): ZIP SHA256 `1bec6c052c547b5f4f36d3920472ead25cbca07dc2b5e654717df6e33ec623b4`,153530002bytes; setup SHA256 `677796ccce2033109a4286dd9844ec8138541e149d568f59d14ab51ab36139a6`,111440109bytes. All17 extracted payload members match; archive integrity and ASCII/UTF16 build-home-path checks pass.464unit tests,4payload path tests and8PowerShell host fixtures pass. Current ownership manifest194e997e4239df8dcde75fc53ff4b3bd410ac8eebcd05143ba55661e443f92ac is checked into source for subsequent installers. Native Windows acceptance remains pending; these unsigned candidates were not published.
Official Microsoft WindowsARM26H2 build26300.9457 Russian ISO verified SHA256311879b09b0a990082bf4e47a1533bf994bc5379d9a41e4d386e5202df2719a1,8487176192bytes. Owner-created fresh VM9F7FB024-EBA7-4556-B7B6-B11626871901 is now namedTER-WinReview-20261205,4CPU/4GB,UEFI/TPM2/hypervisor enabled; guest-tools/unattend CD removed before OS setup. Graphical UEFI Boot Manager and official DVD boot-key prompt observed; OS/EULA/credentials not yet completed. No TPM/SecureBoot/OOBE bypass or password reset used.


#### 2026-12-05 — final shared-source Windows artifacts (not native acceptance)

Exact product source `2db42bfdd67f12338b18b4713ef226a50b64208c`, isolated `.wt/windows-final-artifacts-20261205`, original upstream3666fc549dd57a5360c5782ea7e21556b00887d7/GlobalHotKeys162d401dfe0140b41d1fa349b9aadb4060e739b1. Reused the verified four core files (Xray26.11.9/sing-box1.14.4) without downloads/version changes. Supported package script, self-contained ReadyToRun, capped DOTNET_PROCESSOR_COUNT=2/MSBUILDDISABLENODEREUSE=1; no global build-server shutdown.

ZIP `TER-0.7.0-win-x64.zip` SHA256 `327a655ac5c66f5210b2e5fc91ecb9c99c7ad5d69c286ba4e9b7e0d9fd36174f`,153534221bytes. Setup `TER-0.7.0-setup-x64.exe` SHA256 `889480c39d66514a38d24959f1440216d5a1a50a04f7b5dc705248bd7d0fe19e`,111445993bytes. Both7zz integrity checks passed; all17 extracted setup payload files match ZIP hashes. ASCII/UTF16 build-home-path checks passed over every ZIP payload and all23 extracted NSIS files. Four actual core hashes were found embedded in TER.exe.

Actual TER.exe bundle6.0 manifest/runtimeconfig was parsed read-only using official Microsoft.NET.HostModel Manifest.Write layout; includedFramework Microsoft.NETCore.App10.0.15 was extracted from artifact offset10018304/785bytes, not inferred only from source pin/obj config. This is static bundle evidence, not a native running-runtime claim or an unmodified-byte hash for trimmed/R2R runtime assemblies. New exact owned manifest `1a4873fce27014af6a080bec4ac4824cbde7a52a62b56a4da5588ffcbda47631` registered in signed8f4aac1; all3 approved historical manifests retained and all4 present in extracted cleanup script.

Four installer path-negative tests passed. Existing464common tests belong to reviewed2db source verification; they were not redundantly rerun during packaging. TER.exe/setup remain Authenticode-unsigned; no Windows installation/update/uninstall/DPI/DPAPI/VPN acceptance or publication is claimed here. Exact artifacts and hashes handed to the native Windows helper; existing owner profiles/VM and other worktrees unchanged. Receipt: inventory reconciliation-20261205/windows-final-2db-artifacts.json.


## Windows 0.7.1 review candidate (6 December 2026)

Build with the existing `bash package-ter-win.sh`, then `python3 installer/build-windows-installer.py dist/TER-0.7.1-win-x64.zip --version 0.7.1 --manifest-only --register-manifest` and commit the reviewed generated manifest before the final installer build. Reuse unchanged Xray v26.11.9, sing-box v1.14.4, their side DLLs and geo assets from the verified published 0.7.0 ZIP (SHA256 `327a655ac5c66f5210b2e5fc91ecb9c99c7ad5d69c286ba4e9b7e0d9fd36174f`). Corresponding source is the signed immutable `v0.7.1-win-review1` review tag; publish that exact source before distributing the candidate. Keep latest/update publication separate until native Windows elevated TUN Connect/HTTPS/DNS/Disconnect and profile-preserving upgrade acceptance. Config/unit tests do not establish native dataplane success.

## Manual Windows shared-test job (5 December 2026)

`.github/workflows/windows-shared-tests.yml` runs separately from installer acceptance, manually on the disposable `windows-2022` hosted runner. It requires the public snapshot's bundled pristine upstream at `UPSTREAM_COMMIT`. A standard `ubuntu-24.04` preparation job applies the existing Unix overlay without `--rename-assembly` and transfers the applied source using pinned artifact actions, a SHA256 check and the exact triggering commit marker. The Windows job builds the existing TUnit project with SDK10.0.401, and executes selected existing classes with a separately SHA512-verified official runtime10.0.15. No core download, application launch, real backend/account action, publication or credentials are required.

The selected classes are WindowsFinish, Handover, HandoverResume, WinUpdate, WinInstallGate, UpdateStaging, Security and SecretStore (`Termitus…Tests`). WinHarden runs separately with the existing Debug test-instance flag because hosted Windows is administrative and that class explicitly asserts the inactive/non-elevated path. The existing module initializer uses `FakeSecretBackend`, so this job does **not** establish native DPAPI, privileged ACL, actual installer, GUI/DPI or VPN acceptance. Successful Mac tests do not establish this Windows execution either. Preserve the actual job/class results before claiming the targeted native Windows checks passed.

The initial Windows shared job47515118987 stopped before compilation: native Git Bash/Perl application failed the existing MainWindow anchor. Anchors remain unchanged. The supported Unix source-preparation path avoids depending on Windows in-place text semantics; Windows still performs the actual compilation and test execution. One tiny disposable native Perl newline diagnostic records the tool path/OS and CRLF count without touching product files. This is not a product test or a waived source check.

#### 8 December2026 — scoped real-ping candidate

The P0 probe candidate keeps the existing5second total budget and custom testURL support. It measures HTTP response headers and checks status, disposing each response; it does not fetch the custom page body for latency. Default generate_204 endpoints require204 without redirects; other configured HTTP(S) URLs accept2xx. A confirmed first sample survives a second internal timeout, while explicit cancellation discards the operation. Full-sweep freshness requires terminal outcomes for every profile and no test-engine failure; incomplete rows remain unknown. No version/artifact/update change is implied. Native Mac/Windows owner-isolated UI and matched sequential/batch network checks remain separate acceptance gates.

Source evidence for the P0 candidate: fourteen new test cases include the actual malformed-batch catch, an actual owned HTTP client with large missing body/200/401/500, real five-second second-sample deadline, caller cancellation, response disposal, delayed queued-owner changes, profile/feed/policy mutation, captured profile isolation, and an owned SOCKS/HTTP measurement whose owner changes before persistence (no ProfileEx or callback write). They do not prove a live remote VPN, privileged TUN, UI rendering or all complex-chain semantics. Local tests use loopback fixtures only and preserve the owner app/profile/proxy. No release artifact is produced here.

Final source candidate validation:533 common tests passed, zero failures/skips; Release osx-arm64 compilation passed with0errors/6existingwarnings. Per-result guards read only the selected profile and its subscription, with full catalog hashing reserved for completion/Connect boundaries; no per-result whole-catalog scan. Full runtime/native mixed-outcome UI acceptance remains pending.

### 15 December 2026 — source clarity local QA candidate

Source worktree: `.wt/desktop-source-clarity-20261214`, based on private 6a0dabf
(product 429ac6e, public v0.7.3 97351381). Relevant product files were compared
against public main f5712f3 and matched before editing. Always start from the
pinned clean upstream 3666fc5; reapplying the full overlay to an already applied
projection duplicated MainWindow attributes in the first attempt.

Debug build (`dotnet build ... -c Debug -m:1`) and the full existing TUnit runner
(`dotnet test --project ServiceLib.Tests/ServiceLib.Tests.csproj -c Debug
--maximum-parallel-tests 1`, from `upstream/v2rayN`) passed: 537/537, no skips.
The local QA bundle `/private/tmp/TER Source Clarity QA 20261214.app` contains
that exact Debug host, v2rayN.dll and ServiceLib.dll. It requires DOTNET_ROOT;
use only a unique TER_TEST_INSTANCE and fresh portable/synthetic data. No owner
profile was copied. Its 0.7.3 version is local QA metadata, not permission to
replace immutable public 0.7.3. Keep the existing Mac DMG/signature/updater and
Windows shared/native/installer/old-profile gates before any future publication;
latest stays unchanged. Native presentation QA must include narrow Home/Servers
and the popover, mixed/disabled/manual sources, partial/unknown results and the
actual-running-versus-queued-selected profile. Android requires its own work.
