# Reader → Firebase → App (live data bridge)

This connects your **Reader** (Telegram → threats → AI → analytics) to the
**Flutter app** through your Firebase Realtime Database. The Reader publishes the
same state JSON it builds for `map.html` to the RTDB node `state`; the app
streams that node and shows real threats, real AI analysis and real analytics.

```
Telegram ─▶ Reader (ThreatTracker + AiAdvisor) ─▶ RTDB /state ─▶ Flutter app
```

## What was added (code — already done)
- `src/Reader/FirebasePublisher.cs` — PUTs JSON to `<db>/state.json`.
- `MapWriter.BuildState()` returns the state JSON; `MapWriter.Write()` also
  publishes it when `MapWriter.Publisher` is set. All existing `Write()` calls
  publish automatically — no other Reader code changed.
- `Program.cs` — enables the publisher when `firebase_db_secret` is present.
- App: `MapDataController` streams the `state` node (already wired); a live
  snapshot replaces the demo scene.

## What you do (Firebase console — ~2 min, one time)

### 1. Give the Reader write access — a database secret
Firebase console → ⚙ **Project settings** → **Service accounts** →
**Database secrets** (legacy) → reveal/create → copy the secret.

Add it to `src/Reader/secrets.local.txt` (gitignored):
```
firebase_db_secret=PASTE_THE_SECRET_HERE
# optional, defaults to the project DB:
# firebase_db_url=https://waralarm-c8c1f-default-rtdb.europe-west1.firebasedatabase.app
```
The Reader writes with this secret, which bypasses the rules below.

> If "Database secrets" is hidden, click the ⋮/"legacy" hint on that page to
> show it. (A full service-account token also works, but the secret is simplest
> for a single server.)

### 2. Let the app read only the `state` and `areaLog` nodes
Firebase console → **Realtime Database** → **Rules** → set and **Publish**:
```json
{
  "rules": {
    ".read": false,
    ".write": false,
    "state": { ".read": true, ".write": false },
    "areaLog": { ".read": true, ".write": false }
  }
}
```
This exposes **only** the live-state node and the alarm history by raion
(`areaLog/<oblast>/<day>`, written by `AreaLog.cs`, read once by the app's
analytics for the user's places) for public (guest) read, matching the MVP's
no-auth design. Everything else stays locked. The Reader still writes via the
secret.

## Run it
1. Start the Reader: `cd src/Reader && dotnet run`
   → it prints `🔥 Firebase ВКЛ → публікую стан у …/state.json`.
2. Open the app. It switches from **ДЕМО** to live automatically once data
   arrives; the map header shows "Живі цілі…". (You can also turn
   Settings → Дані → Демо-дані off.)

## Notes
- Publishing is fire-and-forget and never blocks the Reader; if Firebase is
  unreachable it logs a throttled warning and keeps going.
- No secrets are committed — `secrets.local.txt` is gitignored.
- Cost: RTDB writes are tiny JSON documents on each update; well within the free
  tier for this usage.

## Чат застосунку (сервер-ретранслятор)

Застосунок не пише в публічний чат напряму. Він кладе запит у свою «скриньку» `chat/in/<uid>`
(писати може будь-хто, читати — тільки сервер), а `ChatRelay` на сервері перевіряє й публікує:
`chat/msgs` (повідомлення), `chat/media/<id>` (фото / голосові), `chat/profiles`, `chat/ava/<uid>`.
Причина відмови з'являється в `chat/res/<uid>/<id>`.

- Правила доступу до вузла `chat` сервер дописує в Firebase **сам** при старті (нічого в консолі робити не треба).
- Вхід у чат — дата народження, 13+ (менше — чат закритий; дата лишається на пристрої), далі профіль.
- Ключ пристрою: перший запит закріплює ключ за uid — під чужим профілем не напишеш.
- Ліміти: 30 повідомлень / 5 хв, фото ≤ 350 КБ (застосунок стискає й прибирає EXIF/GPS), голосове ≤ 2 хв.
- Модерація: 3 скарги від різних людей — повідомлення сховане; блокування — локально в застосунку.
- Адміністратори: у застосунку «Профіль → Мій ID (копіювати)», потім у `secrets.local.txt`
  або `settings.local.txt` додай `chat_admins=<id1>,<id2>`. Адмін видаляє будь-що, банить, має ✔ біля імені.
- Зберігаються останні 400 повідомлень; старіші разом із файлами видаляються.
- Налагодження без Telegram: `dotnet run -- chatrelay <url> <secret> [admin-uid]`.
- Дозвіл батьків (до 13 років): на телефоні дитини екран «Чат — з 13 років» показує код пристрою.
  Адмін вставляє його в «Профіль → Дозвіл дитині» (або власник сервера пише `chat_kids=<код>` у
  `secrets.local.txt`, або вручну в консолі Firebase: Realtime Database → chat → kids → `<код>` = `true`).
  Дозвіл — саме на цей телефон, не на дату народження; «Зняти» закриває чат знову.

## Карта ночі в «Підсумках» (`nightMaps`)

Застосунок показує ту саму карту, що бот публікує вранці, — за будь-який вибраний період (до 31 дня, не старший 2 місяців), і замовляє її сам, без кнопки. До 3 діб сервер збирає її з історії каналів Telegram, довше — з журналу постів (`journal/*.jsonl`, звіти ПС ЗСУ — сумою). Заголовок — «Підсумок ночі» для нічного вікна, інакше «Підсумок періоду».
Малює її лише сервер (з історії каналів Telegram), тому черга йде через Firebase:

- застосунок кладе запит `nightMaps/req/<f>_<t>` = `{f, t, ts}` (f/t — хвилини епохи Unix; писати може будь-хто, лише новий запит);
- `NightMaps` на сервері (раз на 8 с) по одному збирає карту й кладе `nightMaps/img/<f>_<t>` = `{f, t, ts, jpg (base64), cap}`;
- стан — `nightMaps/st/<f>_<t>` = `{s: queued|busy|done|error, m}`; `img` і `st` читаються публічно;
- ранкова ніч (18:00 → 08:00) публікується туди сама, тож «Ніч» відкривається одразу;
- ліміти: одна збірка за раз, пауза 20 с, 12 збірок на годину; зберігаються останні 40 карт.

Правила доступу до вузла `nightMaps` сервер дописує сам при старті (як і для `chat`).

## Журнал цілей (`targetLog`) — мапа періоду в «Підсумках»

`TargetLog` на сервері раз на 10 хв перебирає журнал постів (`journal/<день>.jsonl`, до 60 днів) тим самим розбором,
що й карта ночі бота, і публікує `targetLog/<yyyy-MM-dd>` = `{"p": [[хв, тип, N, місце, lat, lon, (oLat, oLon)]]}`.
Типи: `shahed`, `jet` (реактивні), `cruise`, `hyper`, `balist` (з районом пуску), `kab`, `avia`, `fpv`, `banderol`, `launch` (пуски шахедів).
Місце з `*` — лише область (точне місто не назване). Минулі дні публікуються один раз (історія відновлюється з журналу сама),
сьогодні — щоразу, коли журнал змінився. Читання публічне; правило сервер дописує сам.
Офлайн-перевірка дня: `dotnet run -- targetlog journal/2026-12-01.jsonl out.json`.

## Знижена загроза балістики (`state.ballThreat.active[].low`)

Загроза балістики в області має три стани:
- «Загроза балістики…», «Ще балістика на Київ» — повна (☄, ⭐ щонайменше 4);
- «чисто по балістиці», «поки без цілей / без фіксації», «поки тиша» — знижена: `low: true`, ⭐ щонайменше 2 (ракет зараз немає, але загроза пуску діє); новий пост про загрозу знову робить її повною;
- «відбій загрози», «очікуємо / чекаємо на відбій», «буде відбій» — знято (області немає в `active`).
