# TER — VPN-клиент для macOS (и скоро Windows)

**TER** — простой клиент для сервиса TeRMiTuS: одна кнопка «Подключить», автоматический
выбор быстрого сервера, российские сайты открываются напрямую. Основан на открытом проекте
[v2rayN](https://github.com/2dust/v2rayN) (© 2dust), распространяется под **GPL-3.0**.

- Скачать готовое приложение: раздел **Releases** этого репозитория или https://termitus.online/app/
- Поддержка: Telegram-бот TeRMiTuS (кнопка «Поддержка» есть и в самом приложении).

## Что внутри репозитория

| Путь | Что это |
|---|---|
| `upstream/` | Исходный код v2rayN без изменений (коммит из `UPSTREAM_COMMIT`), вместе с подмодулем `GlobalHotKeys` |
| `termitus/overlay/` | Весь наш код: новые экраны, вход, оплата, проверка связи, обновления и тесты |
| `apply-changes.sh` | Накладывает наш код и брендинг на `upstream/` |
| `package-ter-osx.sh` | Собирает `TER.app` и `.dmg` |
| `termitus/tools/sign_release.py` | Проверка подписи обновлений (Ed25519). Приватного ключа здесь нет |
| `BUILD.md` | Подробная инструкция по сборке |

## Собрать самому (macOS, Apple Silicon)

```bash
brew install --cask dotnet-sdk        # нужен .NET 10 SDK
git clone https://github.com/Zubrail/TER-desktop.git && cd TER-desktop
bash apply-changes.sh ./upstream
cd upstream/v2rayN && dotnet build ServiceLib.Tests/ServiceLib.Tests.csproj -c Debug \
  && ./ServiceLib.Tests/bin/Debug/net10.0/ServiceLib.Tests      # тесты
cd ../.. && bash package-ter-osx.sh                                # TER.app + .dmg в dist/
```

Ядра (Xray-core, sing-box) и геофайлы скачиваются при сборке, их версии и ссылки на исходники
перечислены в `THIRD-PARTY-NOTICES.txt` внутри приложения.

## Приватность

Клиент не собирает статистику и не ведёт журнал посещённых сайтов. Журнал ядра выключен,
локальный прокси слушает только этот компьютер. В отчёт о проблеме не попадают ссылка
подписки, ключи, адреса серверов и имя пользователя компьютера (это можно проверить по коду
`TermitusDiagnostics.cs` и тестам).

## Лицензия и бренд

Код — **GPL-3.0** (см. `LICENSE`). Имя **TER / TeRMiTuS** и логотип лицензией не покрываются,
см. `TRADEMARKS.md`.

---

**English.** TER is a simple VPN client for the TeRMiTuS service, a fork of
[v2rayN](https://github.com/2dust/v2rayN) licensed under GPL-3.0. `upstream/` holds the
unmodified v2rayN source, `termitus/overlay/` holds our changes, and `apply-changes.sh` merges
them. Build steps are above. The TER/TeRMiTuS name and logo are not covered by the GPL (see `TRADEMARKS.md`).

## Учёт отдельного доступа / Separate access accounting

TER использует случайный ID приложения, отдельный от ID пробного доступа и серийного номера устройства. На сервере сохраняется защищённая привязка к аккаунту вместо исходного ID. Совместимый сторонний клиент может передать свой ID; в аккаунтах без строгого допуска клиенты без ID продолжают работать по прежней общей ссылке и могут быть неразличимы. В аккаунтах со строгим допуском новое подключение сначала ожидает разрешения управляющего устройства. После переустановки ID может измениться и занять новое место. Один скопированный ID не доказывает одно устройство.

TER uses a random app ID, separate from the trial ID and device serial number. The server stores a protected account binding instead of the original ID. A compatible third-party client may send its own ID; for accounts without strict admission, clients without an ID keep using the existing shared link and may be indistinguishable. For strict accounts, new access first waits for a managing device’s approval. Reinstalling may change the ID and use another slot. A copied ID does not prove a single device.

The new ID is retained on logout and app updates, never logged, and sent only to the exact first-party HTTPS login endpoint and ordinary subscription GETs. Redirects cannot forward it. Backend pilot and strict-admission settings are controlled separately; shipping this client does not enable them or establish a physical-device census. An expired/revoked binding is not restored by generating another ID. Preparation503 or binding-conflict409 retains the existing subscription and profiles. Legacy shared keys are not silently invalidated.

При начале входа через Telegram сервер может сохранить именованный хеш этого ID в ожидающем входе на срок до 24 часов, даже пока аккаунт неизвестен. Исходный ID не сохраняется. Кнопка «Подтвердить привязку через Telegram» для уже существующего управляющего доступа передаёт его действующий токен только нашему HTTPS endpoint входа. На сервере в ожидающем входе остаются лишь ID доступа и хеш токена. Без подтверждения поддержки этого шага приложением сервера Telegram не открывается. Подтверждённая привязка того же доступа не импортирует профили и не перезапускает текущее подключение.

When Telegram login starts, the server may retain a namespaced digest of this ID in the pending login for up to 24 hours, even before an account is known. After confirmation it can create the protected account binding under the applicable server policy; it does not retain the raw ID. An explicit “Confirm this binding through Telegram” action can send the existing managing device token to the same first-party login endpoint. The pending login retains only the referenced Device ID and token hash. The client requires an explicit proof acknowledgement before opening Telegram and preserves the existing subscription, profiles and running connection on refusal. A confirmed upgrade of the same managing bearer does not import profiles or restart the core.

В строгом аккаунте новая заявка сама по себе не создаёт доступ и не списывает деньги. Управляющее устройство отдельно подтверждает предел стоимости 0 или 50 ₽ либо отклоняет заявку. Цена может измениться: тогда требуется новое явное подтверждение. До разрешения и при отказе/истечении заявки рабочие профили, выбранный сервер и текущее подключение сохраняются; случайный ID не сбрасывается. После успешного импорта индивидуальная ссылка заменяет общую только вместе с обновлёнными профилями; ошибка сохранения откатывает обе части.

For strict accounts, a pending request creates no access credential and debits nothing. A managing device explicitly approves a maximum cost of 0 or 50 RUB, or declines. A higher price requires another confirmation. Pending, declined or expired requests retain existing profiles, selection and connection, and never reset the random ID. After a successful import, the individual subscription URL replaces the shared one atomically with the imported profiles; a storage failure rolls back both.

When the user explicitly presses **Connect** for a normal TER link, a pending approval
is checked automatically by one cancellable task. It keeps the same installation ID,
request and original deadline (at most ten minutes), respects Retry-After (at least
five seconds), and never confirms a charge. Cancellation, logout, another import or
account change ends the wait. Only a trusted individual-device URL returned with a
successful feed can complete a pending import. The existing Connect operation then
continues only for that original user intent and only while disconnected or in an
error state; an already working tunnel is retained. The manager's pending list is
refreshed read-only by the existing lifecycle tick while Account is visible.
