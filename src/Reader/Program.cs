using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using TL;
using WTelegram;

// ── WarAlarm · Фаза 1 · Живая тревога ────────────────────────────────────────
// Слушает каналы в реальном времени, разбирает угрозы нужным парсером,
// фильтрует по твоему району и воет сиреной, когда цель касается тебя.

try { Console.OutputEncoding = Encoding.UTF8; } catch { /* консоль без юникода — не критично */ }

// ── ТВОИ НАСТРОЙКИ (settings.local.txt — меняй без пересборки) ────────────────
var cfgPath = File.Exists("settings.local.txt") ? "settings.local.txt"
            : File.Exists("src/Reader/settings.local.txt") ? "src/Reader/settings.local.txt" : "settings.local.txt";
var cfg = LoadConfig(cfgPath);
string MyDistrict  = cfg.GetValueOrDefault("my_district", "Салтівський"); // дом: Салтівка, 602-й мкр
string MyOblast    = cfg.GetValueOrDefault("my_oblast", "Харківська");
string MyCity      = cfg.GetValueOrDefault("my_city", "Харків");
bool WatchKharkiv  = cfg.GetValueOrDefault("watch_kharkiv", "true") != "false";
bool WatchKyiv     = cfg.GetValueOrDefault("watch_kyiv", "true") != "false";
int OtboiMinSec    = int.TryParse(cfg.GetValueOrDefault("otboi_min_seconds", "90"), out var _os) ? _os : 90;

// Координаты дома для карты и ETA: my_lat/my_lon из настроек, иначе центр района.
double HomeLat = double.TryParse(cfg.GetValueOrDefault("my_lat", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var _hla)
    ? _hla : (ThreatGeo.Of(MyDistrict)?.lat ?? 50.063);
double HomeLon = double.TryParse(cfg.GetValueOrDefault("my_lon", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var _hlo)
    ? _hlo : (ThreatGeo.Of(MyDistrict)?.lon ?? 36.310);
var tracker = new ThreatTracker((HomeLat, HomeLon));
// 📡 Хаб усіх каналів моніторингу (neptun.in.ua/dzherela): розбір, звірка, статистика.
var hub = new SourceHub();
MapWriter.SourcesJson = hub.Json(DateTime.Now); // каталог видно в застосунку одразу після старту
const string MapPath = "map.html";
// Доп. места для карты: строка settings  places=Назва@широта,довгота;Назва2@...  (необязательно).
List<(string name, double lat, double lon)> ParsePlaces(string raw)
{
    var list = new List<(string, double, double)>();
    foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var at = part.Split('@');
        if (at.Length != 2) continue;
        var ll = at[1].Split(',');
        if (ll.Length == 2
            && double.TryParse(ll[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var la)
            && double.TryParse(ll[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var lo))
            list.Add((at[0].Trim(), la, lo));
    }
    return list;
}
var extraPlaces = ParsePlaces(cfg.GetValueOrDefault("places", ""));

// Иконка приложения (щит+тризуб, скруглённая) → data-URI для шапки и favicon карты.
foreach (var ip in new[] { "WarAlarm-rounded.svg", "../../WarAlarm-rounded.svg" })
    if (File.Exists(ip))
    {
        try { MapWriter.IconUri = "data:image/svg+xml;base64," + Convert.ToBase64String(File.ReadAllBytes(ip)); } catch { }
        break;
    }

// Настройки для вкладок «Мої місця»/«Налаштування» на карте (ntfy уточним после логина).
MapWriter.Config = new MapWriter.Cfg(MyDistrict, MyCity, MyOblast, WatchKharkiv, WatchKyiv, OtboiMinSec, false, extraPlaces);

// Локальные каналы Харькова → точность до района (парсер KharkivMonitor).
var khChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{ "kharkivlife", "truexakharkiv", "kharkov_times", "tlknewsua" };
// Локальные каналы Киева → уровень города (парсер KyivMonitor). Ты бываешь в Киеве.
var kyChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{ "nebo_raketa", "chyste_neboo" };
// Всеукраинские каналы-сводки → уровень город/область (парсер ThreatParser).
// По умолчанию @rozvidkaneba («Розвідка неба») — постит ЧАЩЕ (каждые неск. минут во
// время налёта) и СТРОГО в формате «Область:\nNх ТИП курсом на Місто», который наш
// парсер читает нативно; каждый пост — полный срез по областям (идеально под SweepKind).
// Меняется в settings.local.txt:  ua_channels=rozvidkaneba,raketa_trevoga,...
var uaChannels = new HashSet<string>(
    cfg.GetValueOrDefault("ua_channels", "rozvidkaneba")
       .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
       .Select(s => s.TrimStart('@')),
    StringComparer.OrdinalIgnoreCase);

// 🔌 Каналы про свет (отключения/восстановления) → PowerMonitor. По умолчанию
// @esvitlo_kyiv_ua («єСвітло Київ»). Настраивается: power_channels=esvitlo_kyiv_ua,...
var powerChannels = new HashSet<string>(
    cfg.GetValueOrDefault("power_channels", "esvitlo_kyiv_ua")
       .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
       .Select(s => s.TrimStart('@')),
    StringComparer.OrdinalIgnoreCase);

// 🔋 Твоя черга відключень (група 1..57 у графіках ДТЕК). 0 = не задана → алертів по групах нема.
int PowerGroup = int.TryParse(cfg.GetValueOrDefault("power_group", "0"), out var _pg) ? _pg : 0;

// ПРИВАТНЫЕ каналы-радары (у них нет @username) → парсер UA, матчим по числовому ID.
// Розвідка неба пішла в закритий канал (ID 1913069725); публічний @rozvidkaneba помер.
// Настраивается: private_ua_channels=1913069725,...
var privateUaIds = new HashSet<long>(
    cfg.GetValueOrDefault("private_ua_channels", "1913069725")
       .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
       .Select(s => long.TryParse(s, out var id) ? id : 0)
       .Where(id => id != 0));

// 🚀 Канали пусків і «скільки в повітрі» → LaunchFeed. За замовч. @ukraine_pyxx
// («Повітряний простір | Напрямок ракет» — чітко пише хвилі пусків по аеродромах).
// Налаштовується: launch_channels=ukraine_pyxx,...
var launchChannels = new HashSet<string>(
    cfg.GetValueOrDefault("launch_channels", "ukraine_pyxx") // @vinny_banut більше не існує; перейменований канал ловиться за назвою
       .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
       .Select(s => s.TrimStart('@')),
    StringComparer.OrdinalIgnoreCase);
// Ті самі канали пусків — ще й за НАЗВОЮ (якщо пішли в приват / змінили @username,
// як @ukraine_pyxx 14.10). Налаштовується: launch_titles=Напрямок ракет,...
var launchTitles = cfg.GetValueOrDefault("launch_titles", "Напрямок ракет")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
bool IsLaunchTitle(string? t) => t is { Length: > 0 } && launchTitles.Any(x => t.Contains(x, StringComparison.OrdinalIgnoreCase));
List<Channel> nightOfficialChs = new(); // канали звітів ПС ЗСУ (для пізнього звіту)
int airReported = 0;                         // 🚀 «у повітрі» за оцінкою моніторів (@ukraine_pyxx)
DateTime airReportedAt = DateTime.MinValue;
LaunchBatch? lastBatch = null;               // остання хвиля пусків
DateTime? carrierUp = null;                  // 🛫 коли злетів МіГ-31К (null — сів або не злітав)
// Єдиний підпис постів у каналі (курсивом, щоб не відволікав від суті).
// Підпис постів основного каналу: «🤖 WarAlarm» — посилання на бота (мітка ch_main — звідки прийшли).
static string ChannelFoot() => TelegramBot.Link("ch_main") is { } bl
    ? $"<i><a href=\"{bl}\">🤖 WarAlarm</a> · дані приблизні</i>" : "<i>🤖 WarAlarm · дані приблизні</i>";
var launchLog = new List<(DateTime at, LaunchBatch b)>(); // 🌙 усі хвилі — для «що вже пущено цього вечора»
// Області з офіційною тривогою зараз (цикл офіційних тривог) — для «⏰ коли тривога тут».
var ActiveAlarmOblasts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
DateTime lastBatchAt = DateTime.MinValue;
// Скільки «у повітрі» показувати: свіжа оцінка моніторів (≤45 хв) або сума цілей на карті — що більше.
int AirborneNow(int onMap) =>
    DateTime.Now - airReportedAt < TimeSpan.FromMinutes(45) ? Math.Max(airReported, onMap) : onMap;
void PublishAir()
{
    static string J(string x) => x.Replace("\\", "\\\\").Replace("\"", "\\\"");
    long Ms(DateTime d) => d == DateTime.MinValue ? 0 : ((DateTimeOffset)d.ToUniversalTime()).ToUnixTimeMilliseconds();
    var origins = lastBatch is null ? "" : string.Join(", ", lastBatch.Items.Select(i => $"{i.Origin} {i.N}{(i.Reactive ? " реакт." : "")}"));
    MapWriter.AirJson = $"{{\"reported\":{airReported},\"ts\":{Ms(airReportedAt)},\"launched\":{lastBatch?.Total ?? 0},"
        + $"\"launchedTs\":{Ms(lastBatchAt)},\"launchedAt\":\"{J(lastBatch?.When ?? "")}\",\"origins\":\"{J(origins)}\"}}";
}

// Внутренние логи WTelegram уводим в файл, чтобы консоль оставалась чистой.
WTelegram.Helpers.Log = (level, message) =>
{
    File.AppendAllText("WTelegram.log", message + Environment.NewLine);
    if (level >= 4) Console.Error.WriteLine("⚠ " + message); // ошибки всё же покажем
};

Dictionary<string, string>? secrets = null;

// ── Настоящий ИИ (Claude API) — если задан ai_api_key в secrets.local.txt ─────
LoadSecrets();
var aiKey = SecretOpt("ai_api_key");
AiAdvisor? advisor = aiKey is { Length: > 0 }
    ? new AiAdvisor(aiKey, SecretOpt("ai_model"), SecretOpt("ai_provider"), SecretOpt("ai_base_url"))
    : null;
MapWriter.Config = MapWriter.Config! with { Ai = advisor is not null };
var aiLast = DateTime.MinValue;
var aiSig = "";

// ── Міст до Firebase: публікуємо живий стан у RTDB для застосунку ─────────────
// Ключ шукаємо в secrets.local.txt АБО settings.local.txt (cfg) — де зручніше.
var fbUrl = SecretOpt("firebase_db_url")
    ?? (cfg.TryGetValue("firebase_db_url", out var fu) && fu.Length > 0 ? fu : null)
    ?? "https://waralarm-c8c1f-default-rtdb.europe-west1.firebasedatabase.app";
var fbSecret = SecretOpt("firebase_db_secret") ?? cfg.GetValueOrDefault("firebase_db_secret");
if (!string.IsNullOrWhiteSpace(fbSecret))
{
    MapWriter.Publisher = new FirebasePublisher(fbUrl, fbSecret);
    Console.WriteLine($"🔥 Firebase ВКЛ → публікую стан у {fbUrl}/state.json (застосунок бачитиме живі дані).\n");
}
else
{
    Console.WriteLine("🔥 Firebase ВИКЛ. Щоб застосунок бачив живі дані — додай  firebase_db_secret=...  у secrets.local.txt або settings.local.txt\n");
}

// Зведення обстановки для ШІ — загальне, без «дому» власника сервера: порада йде в застосунок і бот усім.
string BuildSituation()
{
    var now = DateTime.Now;
    var active = tracker.Active.Where(t => !t.Down && !t.Launch && t.Pos is not null).OrderByDescending(t => t.LastUpdate).ToList();
    var sb = new StringBuilder();
    if (active.Count == 0) { sb.AppendLine("Активних повітряних загроз над Україною зараз немає."); return sb.ToString(); }
    sb.AppendLine($"Активні цілі над Україною ({active.Sum(t => Math.Max(1, t.Amount))} бортів), свіжіші спершу:");
    foreach (var t in active.Take(15))
    {
        var p = t.DrawPos(now) ?? t.Pos!.Value;
        sb.AppendLine($"- {ThreatTracker.Label(t)}{(t.Amount > 1 ? $" ×{t.Amount}" : "")}: {t.PlaceLabel} ({OblastGeo.Region(p.lat, p.lon)}), "
            + $"стадія «{ThreatTracker.StageLabel(t)}»{(t.CourseTo is { } c ? $", курсом на {c.name}" : "")}.");
    }
    return sb.ToString();
}

// Запрашивает ИИ (в фоне, с троттлингом) и кладёт ответ на карту.
Task MaybeAi(bool force)
{
    if (advisor is null) return Task.CompletedTask;
    // Безкоштовна добова квота Gemini скінчилася за один вечір: питали кожні 3 хв, поки
    // цілі ближче 60 км (~20 запитів/год). Тепер — не частіше 10 хв і лише коли змінилось,
    // хто поруч і як (ціль, стадія, відстань з кроком 10 км); без змін — раз на 30 хв.
    if (!force && DateTime.Now - aiLast < TimeSpan.FromMinutes(10)) return Task.CompletedTask;
    var near = tracker.Active.Where(t => t.DistKm is { } d && d <= 60).ToList();
    if (!force && near.Count == 0) return Task.CompletedTask; // только близкие цели
    var sig = string.Join(";", near.Select(t => $"{t.Id}/{t.Stage}/{(int)(t.DistKm!.Value / 10)}").Order());
    if (!force && sig == aiSig && DateTime.Now - aiLast < TimeSpan.FromMinutes(30)) return Task.CompletedTask;
    aiSig = sig;
    aiLast = DateTime.Now;
    var situation = BuildSituation();
    _ = Task.Run(async () =>
    {
        var reply = await advisor.Analyze(situation);
        if (reply is null) return;
        MapWriter.AiText = reply; MapWriter.AiAt = DateTime.Now;
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        Ui.Line(ConsoleColor.Magenta, "🤖 ІІ: " + reply);
    });
    return Task.CompletedTask;
}

Console.WriteLine("=== WarAlarm · ридер каналов (Фаза 0/1) ===\n");

// ── Оффлайн-разбор целей (без Telegram):  dotnet run -- parse [файл] ─────────
if (args.Length >= 1 && (args[0].Equals("parse", StringComparison.OrdinalIgnoreCase)
                      || args[0].Equals("parsefile", StringComparison.OrdinalIgnoreCase)))
{
    RunParseDemo(args.Length >= 2 ? args[1] : "samples.txt");
    return;
}

// ── Тест словника засобів (оффлайн):  dotnet run -- weapons [файл]  (по рядку на фразу)
if (args.Length >= 1 && args[0].Equals("weapons", StringComparison.OrdinalIgnoreCase))
{
    var lines = args.Length >= 2 && File.Exists(args[1])
        ? File.ReadAllLines(args[1])
        : new[] { "2 ціль на Київ", "Бандероль на Харків", "Швидкісна ціль на Дніпро", "Іскандер-М з Курська", "Ракети Х-101 курсом на Вінницю",
                  "КАБ на Святогірськ", "Реактивний БпЛА на Оболонь", "Шахед на Бровари", "3 х Калібр на Одесу", "Пуск Кинджал" };
    foreach (var raw in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
    {
        var w = WeaponCatalog.Match(raw);
        var ev = ThreatParser.Parse(raw).FirstOrDefault();
        var speed = w is null ? "" : $"{w.SpeedKmh} км/год";
        Console.WriteLine($"{raw,-42} → {(w is null ? "❓ не розпізнано" : $"{w.Kind,-9} «{WeaponCatalog.DisplayName(w) ?? "(лише тип)"}» {speed}{(w.Decoy ? " · приманка" : "")}")}"
            + (ev?.City is { } c ? $" · місто: {c}" : ""));
    }
    return;
}

// ── Тест траєкторій (оффлайн, окремий трекер, без Firebase):  dotnet run -- traj
if (args.Length >= 1 && args[0].Equals("traj", StringComparison.OrdinalIgnoreCase))
{
    var tt = new ThreatTracker((HomeLat, HomeLon));
    var now0 = DateTime.Now;
    foreach (var post in new[] {
        "Балістика з Курська на Харків", "Іскандер-М на Дніпро", "Балістика з Брянська", "Швидкісна ціль на Київ",
        "КАБ на Святогірськ", "КАБи на Куп'янськ", "ФАБ-1500 по Запоріжжю",
        "Харківщина:\n3 БпЛА з Бєлгородщини на Чугуїв", "5 Реактивів з Чернігівщини на Вишгород",
        "Калібр з акваторії Чорного моря на Одесу", "Х-101 на Вінницю" })
    {
        foreach (var ev in ThreatParser.Parse(post))
        {
            var up = tt.IngestUa(ev, now0) ?? (ev.Kind == ThreatKind.Ballistic && ev.City == null ? tt.IngestLaunch(ev, now0) : null);
            if (up is not { } u) { Console.WriteLine($"{post.Replace("\n", " ⏎ "),-48} → (не на карту)"); continue; }
            var t = u.Threat;
            var from = t.From is { } f ? $"{t.FromName}{(t.FromGuess ? "*" : "")} ({f.lat:0.00},{f.lon:0.00})" : "—";
            var fl = t.FlightMin is { } m ? $"{m:0.0} хв" : (t.Launch ? "пуск, ціль невідома" : "—");
            Console.WriteLine($"{post.Replace("\n", " ⏎ "),-48} → {ThreatTracker.Label(t)} · {ThreatGeo.SpeedKmh(t.Kind, t.Ammo):0} км/год · з {from} → {t.LastPlace} · політ {fl} · курс {t.Heading:0}°");
        }
    }
    Console.WriteLine("\n* — район пуску / точка скиду оцінені (канал не назвав)");
    // Картка цілі (як у боті «🛰 Цілі»): найближча до дому.
    if (tt.Active.Where(x => x.Pos is not null).MinBy(x => ThreatGeo.Km(x.Pos!.Value, (HomeLat, HomeLon))) is { } near0)
        Console.WriteLine("\n── Картка цілі ──\n" + TargetText(near0, HomeLat, HomeLon));
    return;
}

// ── Тест руху (оффлайн): ціль, що летить від міста до міста, має лишатись ОДНІЄЮ
//    міткою з реальним курсом (а не «примарою» в кожному місті) + висота з тексту.
//    dotnet run -- move
if (args.Length >= 1 && args[0].Equals("move", StringComparison.OrdinalIgnoreCase))
{
    var tt = new ThreatTracker((HomeLat, HomeLon));
    var t0 = DateTime.Now;
    foreach (var (min, post) in new[] {
        (0.0, "Харківщина:\nШахед на Валки"), (4.0, "Полтавщина:\nШахед на Коломак, висота ~150 м"),
        (9.0, "Полтавщина:\nШахед на Котельву, знижується"), (9.0, "Дніпропетровщина:\n2 шахеди на Павлоград"),
        (13.0, "Полтавщина:\nШахед на Опішню, низько"), (16.0, "Полтавщина:\nмінус шахед біля Опішні") })
    {
        foreach (var ev in ThreatParser.Parse(post)) tt.IngestUa(ev, t0.AddMinutes(min));
        Console.WriteLine($"+{min,4:0} хв  {post.Replace("\n", " ⏎ "),-44} → міток: {tt.Active.Count}");
        foreach (var x in tt.Active)
            Console.WriteLine($"          · {x.Id,-34} {x.LastPlace,-12} курс {x.Heading:0}°{(x.HeadingKnown ? " (реальний)" : " (здогадка)")}"
                + $" · шлях {x.Track.Count} т. · висота {(x.AltM is { } a ? $"{a:0} м" : "—")} {x.AltNote}{(x.Down ? " · DOWN" : "")} · {x.Stage}");
    }
    return;
}

// ── ☄ Тест балістики (оффлайн): пуск → «на Київ» → вибухи → чисто.   dotnet run -- ballistic
if (args.Length >= 1 && args[0].Equals("ballistic", StringComparison.OrdinalIgnoreCase))
{
    var tt = new ThreatTracker((HomeLat, HomeLon));
    var t0 = DateTime.Now;
    void Show(string what) => Console.WriteLine($"{what,-34} → " + (tt.Active.Count == 0 ? "(порожньо)" : string.Join("; ", tt.Active.Select(x =>
        $"{ThreatTracker.Label(x)} ×{x.Amount}{(x.Launch ? " [коло пуску]" : "")}{(x.FlightMin is { } fm ? $" · політ {fm:0.0} хв, пройдено {Math.Min(1, (t0 - x.LaunchAt).TotalMinutes / fm):P0}" : "")}"))));
    foreach (var ev in ThreatParser.Parse("Балістика з Брянська")) tt.IngestLaunch(ev, t0);
    Show("пуск з Брянська");
    foreach (var ev in ThreatParser.Parse("4х Балістики на Київ")) tt.IngestUa(ev, t0);
    Show("«4х Балістики на Київ»");
    t0 = t0.AddSeconds(40);
    Console.WriteLine($"{"«Вибухи у Києві» (+40 с)",-34} → знято: {tt.LandBallistic(ThreatGeo.Resolve("Києві") is { } kp ? (kp.lat, kp.lon) : TypicalRoutes.Kyiv, t0)}");
    foreach (var ev in ThreatParser.Parse("Ще 2 балістики на Київ")) tt.IngestUa(ev, t0);
    Show("«Ще 2 балістики на Київ»");
    Console.WriteLine($"{"«По балістиці чисто»",-34} → збіг: {ThreatTracker.BallisticClear.IsMatch("По балістиці чисто, ймовірні повторні виходи.")}, знято: {tt.ClearBallistic()}");
    foreach (var s in new[] { "Чисто по балістиці", "по швидкісним чисто 📡", "Наразі чисто по швидкісним цілям", "По балістичних ракетах чисто.", "Загроза балістики триває", "4х Балістики на Київ" })
        Console.WriteLine($"   «{s}» → відбій балістики: {ThreatTracker.BallisticClear.IsMatch(s)}");
    return;
}

// ── ✈ Тест зон авіації / КАБ (оффлайн):   dotnet run -- aviation
if (args.Length >= 1 && args[0].Equals("aviation", StringComparison.OrdinalIgnoreCase))
{
    var now0 = DateTime.Now;
    foreach (var (ch, obl, post) in new[] {
        ("sumyregion", "Сумська", "⚠️Активність СУ-34/35⚠️"),
        ("monitor1654", "Харківська", "Активність тактичної авіації на північному напрямку⚠️"),
        ("tlknewsua", "Харківська", "Повторные пуски КАБ на Приколотное/Бурлук⚠️"),
        ("kpszsu", "", "🚀КАБи на схід Дніпропетровщини."),
        ("kpszsu", "", "🚀КАБи на Донеччину."),
        ("times_ukraina", "", "«Fire Point» використовує сало для захисту дронів: кабелі та камери"),
        ("sumygo", "Сумська", "Сушкі кружляють на рф") })
    {
        bool hit = AviationFeed.Ingest(post, obl.Length > 0 ? new[] { obl } : Array.Empty<string>(), ch, now0);
        Console.WriteLine($"{(hit ? "✈" : "·")} @{ch,-12} {post}");
    }
    Console.WriteLine("\nЗони:");
    foreach (var z in AviationFeed.Active)
        Console.WriteLine($"  {z.Canon,-16} частина: {z.Side ?? "—",-6} КАБ: {(z.Kab ? "так" : "ні"),-3} літаки: {(z.Planes ? "так" : "ні"),-3} каналів: {z.Srcs.Count}");
    Console.WriteLine("\nstate.aviation: " + AviationFeed.Json(now0));
    Console.WriteLine("\nБот, Суми: " + (AviationFeed.At(50.91, 34.80) is { } sz ? $"✈ {sz.Canon} (КАБ: {sz.Kab})" : "—"));
    Console.WriteLine("Бот, Київ: " + (AviationFeed.At(50.37, 30.46) is { } kz ? $"✈ {kz.Canon}" : "— (нічого)"));
    return;
}

// ── 📍 Де хаб поставить місце:   dotnet run -- place <назва> [область]
if (args.Length >= 2 && args[0].Equals("place", StringComparison.OrdinalIgnoreCase))
{
    var reg = args.Length >= 3 ? new[] { args[2] } : Array.Empty<string>();
    var p = PlaceFinder.Find(args[1], reg);
    Console.WriteLine(p is { } pp ? $"📍 «{args[1]}» ({string.Join(",", reg)}) → {pp.name} ({pp.lat:0.000}, {pp.lon:0.000})" : $"📍 «{args[1]}» → не знайдено");
    return;
}

// ── 🖼 Картинка карти для бота (оффлайн, без Telegram) — перевірка шрифтів/Skia на сервері:
//    dotnet run -- mappng out.png [demo]   (demo — з кількома вигаданими цілями, щоб оцінити вигляд)
// ── Підсумок ночі з журналів (офлайн):  dotnet run -- nightjr out.png "2026-11-02 18:00" "2026-11-03 08:00" journal/*.jsonl
if (args.Length >= 5 && args[0].Equals("nightjr", StringComparison.OrdinalIgnoreCase))
{
    var nd = NightSummary.FromJournalOfficial(args.Skip(4), DateTime.Parse(args[2]), DateTime.Parse(args[3]));
    File.WriteAllBytes(args[1], MapImage.RenderNight(nd));
    Console.WriteLine(NightSummary.Caption(nd, html: false));
    Console.WriteLine($"точок {nd.Points.Count}, ракетних {nd.Points.Count(p => p.Kind == ThreatKind.Missile)}");
    return;
}

// ── Журнал цілей дня для «Підсумків» (офлайн):  dotnet run -- targetlog journal/2026-12-01.jsonl out.json
if (args.Length >= 3 && args[0].Equals("targetlog", StringComparison.OrdinalIgnoreCase))
{
    var tday = DateTime.Parse(Path.GetFileNameWithoutExtension(args[1]));
    File.WriteAllText(args[2], TargetLog.Build(args[1], tday));
    Console.WriteLine($"✅ {args[2]}: {new FileInfo(args[2]).Length / 1024} КБ");
    return;
}

if (args.Length >= 2 && args[0].Equals("mappng", StringComparison.OrdinalIgnoreCase))
{
    var snap0 = await OfficialAlerts.FetchFull();
    // WA_STATE=state.json (знімок з Firebase) — тривоги й їхні початки звідти: так видно відтінки офлайн.
    if (Environment.GetEnvironmentVariable("WA_STATE") is { Length: > 0 } stf && File.Exists(stf))
    {
        using var sd = System.Text.Json.JsonDocument.Parse(File.ReadAllText(stf));
        Dictionary<string, string> Obj(string k) => sd.RootElement.TryGetProperty(k, out var e) && e.ValueKind == System.Text.Json.JsonValueKind.Object
            ? e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "") : new();
        var rai = Obj("raions"); var whole = Obj("oblastWhole");
        snap0 = snap0 with { ByRaion = rai, ByOblastWhole = whole, ByPolygon = new(whole) };
        if (sd.RootElement.TryGetProperty("alertsSince", out var asn)) AlarmSince.Seed(asn.GetRawText());
    }
    else AlarmSince.Update(snap0, DateTime.Now); // відтінки тривалості (з AreaLog, якщо знає)
    var demoT = new List<Threat>();
    if (args.Length >= 3 && args[2] == "demo")
    {
        Threat T(string id, ThreatKind k, double lat, double lon, double hdg, int n, params (double, double)[] track)
        {
            var t = new Threat { Id = id, Zone = "UA", Kind = k, Pos = (lat, lon), Heading = hdg, Count = n, LastPlace = id };
            t.Track.AddRange(track); t.Track.Add((lat, lon));
            return t;
        }
        demoT.Add(T("Харків", ThreatKind.Drone, 49.99, 36.18, 250, 1, (50.25, 36.9), (50.1, 36.55)));
        demoT.Add(T("Запоріжжя", ThreatKind.Drone, 47.86, 35.10, 300, 2, (47.55, 35.7)));
        demoT.Add(T("Кривий Ріг", ThreatKind.Fpv, 47.80, 33.55, 240, 1));
        demoT.Add(T("Бровари", ThreatKind.Drone, 50.52, 30.95, 245, 3, (50.75, 31.9), (50.62, 31.4)));
        // Невідомі «цілі»: поодинці → реактивний, біля рою шахедів (Бровари) → звичайний.
        demoT.Add(T("Вінниця", ThreatKind.Target, 49.30, 28.10, 70, 1, (49.0, 27.3)));
        demoT.Add(T("Бориспіль", ThreatKind.Target, 50.38, 31.05, 260, 1, (50.3, 31.6)));
        demoT.Add(T("Суми", ThreatKind.Kab, 50.85, 34.95, 200, 1));
        demoT.Add(T("Миргород", ThreatKind.Missile, 49.95, 33.6, 290, 1, (49.4, 35.8), (49.7, 34.7)));
        // Ті самі моделі, що на живій карті: реактивний шахед, бандероль, балістика в польоті
        // з Бєлгорода, КАБ від точки скиду, авіація над РФ, група пуску з Курська.
        var jet = T("Полтава", ThreatKind.Drone, 49.62, 34.2, 265, 1, (49.7, 35.3)); jet.Ammo = "реакт. шахед"; jet.HeadingKnown = true; demoT.Add(jet);
        var band = T("Лозова", ThreatKind.Missile, 48.95, 36.5, 300, 1, (48.6, 37.3)); band.Ammo = "бандероль"; band.HeadingKnown = true; demoT.Add(band);
        var bal = T("Харків-бал", ThreatKind.Ballistic, 49.99, 36.23, 200, 1);
        bal.From = (50.60, 36.59); bal.FromName = "Бєлгород"; bal.To = (49.99, 36.23); bal.LaunchAt = DateTime.Now.AddSeconds(-35); demoT.Add(bal);
        var kab = T("Краматорськ", ThreatKind.Kab, 48.74, 37.58, 300, 1);
        kab.From = LaunchSites.KabRelease((48.74, 37.58)); kab.FromName = "скид КАБ"; kab.FromGuess = true; kab.To = (48.74, 37.58); kab.LaunchAt = DateTime.Now.AddSeconds(-50); demoT.Add(kab);
        AviationFeed.Ingest("💣КАБи на північ Харківщини! Активність тактичної авіації", new[] { "Харківська" }, "demo", DateTime.Now);
        LaunchGroups.Add(LaunchFeed.ParseLaunch("по пусках шахедів:\n15 штук з Курська")!, DateTime.Now.AddMinutes(-40));
        // Ту-22М3 на рубежах (над картою, притиснуті до краю) і Су-34 над Азовським морем.
        AirFleet.Ingest("4 борти Ту-22м3 заходять на пускові рубежі в Брянській області", "demo", DateTime.Now);
        AirFleet.Ingest("Су-34 нарізає кола в акваторії Азовського моря", "demo", DateTime.Now);
    }
    var a0 = RiskModel.For((HomeLat, HomeLon), demoT.Select(t => (t, t.Amount)).ToList());
    var png = MapImage.Render((HomeLat, HomeLon), demoT, $"WarAlarm · {MyCity}",
        $"Ймовірність удару: {a0.Percent}% — {a0.Verdict}", snap0.ByPolygon,
        showHome: true, raionLevels: snap0.ByRaion, oblastWhole: snap0.ByOblastWhole, tone: a0.Cls,
        logo: args.Length >= 4 && CityChannel.Find(args[3]) is { } lc ? $"logo_{lc.Key}.png" : null); // mappng out.png demo kyiv
    File.WriteAllBytes(args[1], png);
    Console.WriteLine($"🖼 {args[1]}: {png.Length / 1024} КБ");
    return;
}

// ── 🌙 Балістика ночі з журналу (оффлайн): скільки ракет по залпах + картинка.
//    dotnet run -- nightball night_ball.log [out.png]
if (args.Length >= 2 && args[0].Equals("nightball", StringComparison.OrdinalIgnoreCase))
{
    var nd = NightSummary.FromBallLog(args[1]);
    foreach (var b in nd.Ballistics)
        Console.WriteLine($"[{b.At:dd.MM HH:mm}] {b.Origin}{(b.Guessed ? "?" : "")} → {b.Target} ×{b.N}");
    Console.WriteLine($"Разом балістики: {nd.Ballistics.Sum(b => b.N)}");
    if (args.Length >= 3) { File.WriteAllBytes(args[2], MapImage.RenderNight(nd)); Console.WriteLine($"🖼 {args[2]}"); }
    return;
}

// ── 🌙 Вечірній прогноз на файлі постів (оффлайн): пости через «---».   dotnet run -- outlook posts.txt
if (args.Length >= 2 && args[0].Equals("outlook", StringComparison.OrdinalIgnoreCase) && args[1].EndsWith(".jsonl"))
{
    // Журнал: усі канали, як живий Reader; підсумок — на кінець кожного вечора (або на [HH:mm]).
    foreach (var file in args.Skip(1).Where(a => a.EndsWith(".jsonl")).OrderBy(f => f))
    {
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out var dd) ? dd : DateTime.Today;
        var until = args.FirstOrDefault(a => Regex.IsMatch(a, @"^\d{1,2}:\d{2}$")) is { } u ? day + TimeSpan.Parse(u) : day.AddDays(1);
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("\"kind\":\"post\"")) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            var r = doc.RootElement;
            var at = day + TimeSpan.Parse(r.GetProperty("t").GetString()!);
            if (at > until) break;
            var ch = r.GetProperty("ch").GetString() ?? "";
            var txt = r.GetProperty("text").GetString() ?? "";
            if (EveningOutlook.Feed(ch, txt, at)) Console.WriteLine($"🌙 {at:HH:mm} @{ch}: {txt.Replace("\n", " ")[..Math.Min(110, txt.Replace("\n", " ").Length)]}");
        }
        var ev = EveningOutlook.EveningOf(until.AddSeconds(-1));
        Console.WriteLine($"\n{EveningOutlook.Title(ev)}\n{string.Join("\n", EveningOutlook.Lines(null))}\n");
    }
    return;
}
if (args.Length >= 2 && args[0].Equals("outlook", StringComparison.OrdinalIgnoreCase))
{
    var at0 = DateTime.Today.AddHours(21);
    foreach (var post in Regex.Split(File.ReadAllText(args[1]).Replace("\r", ""), @"(?m)^---\s*$"))
    {
        var head = post.Trim().Replace("\n", " ");
        Console.WriteLine($"{(EveningOutlook.Ingest(post, at0) ? "🌙" : "· ")} {head[..Math.Min(60, head.Length)]}");
    }
    Console.WriteLine("\n" + EveningOutlook.Title(at0) + "\n" + string.Join("\n", EveningOutlook.Lines("уже пущено ~40 (Курськ, Орел)")));
    Console.WriteLine("\nstate.outlook: " + EveningOutlook.Json(null));
    return;
}

// ── 📒 Звіт журналу постів:   dotnet run -- journal [РРРР-ММ-ДД]
if (args.Length >= 1 && args[0].Equals("journal", StringComparison.OrdinalIgnoreCase))
{
    Journal.Report(args.Length >= 2 ? args[1] : null);
    return;
}

// ── 🔎 Аудит карти по журналу:   dotnet run -- audit journal/2026-11-15.jsonl [HH:mm HH:mm] [-v]
// ── Пошук місця (оффлайн):  dotnet run -- findplace "Доброволье" Харківська
if (args.Length >= 2 && args[0].Equals("findplace", StringComparison.OrdinalIgnoreCase))
{
    var reg = args.Skip(2).ToArray();
    Console.WriteLine($"Find:   {PlaceFinder.Find(args[1], reg)}");
    if (reg.Length > 0) Console.WriteLine($"FindIn: {PlaceFinder.FindIn(args[1], reg[0])}");
    Console.WriteLine($"Unique: {PlaceFinder.Unique(args[1])}");
    Console.WriteLine($"Resolve:{ThreatGeo.Resolve(args[1])}");
    return;
}

// ── «на Київщину» — курс цілі з сусідньої області, а не нова мітка в центрі (оффлайн):  dotnet run -- intotest
if (args.Length >= 1 && args[0].Equals("intotest", StringComparison.OrdinalIgnoreCase))
{
    void Run(string title, params (int min, string ch, string text)[] posts)
    {
        Console.WriteLine($"\n── {title}");
        var hub = new SourceHub(); var tr = new ThreatTracker((50.45, 30.52));
        var t0 = DateTime.Today.AddHours(2);
        foreach (var (min, ch, text) in posts)
        {
            var at = t0.AddMinutes(min);
            if (SourceCatalog.Get(ch) is not { } si) { Console.WriteLine($"   нема каналу {ch}"); continue; }
            var r = hub.Process(si, text, at);
            foreach (var he in r.Confirmed) tr.IngestUa(he.Ev, at, (he.Place, he.Pos.lat, he.Pos.lon));
            Console.WriteLine($"   +{min,2} хв «{text}»");
            foreach (var t in tr.Active.Where(x => !x.Launch))
            {
                var p = t.DrawPos(at)!.Value;
                Console.WriteLine($"        {ThreatTracker.Label(t),-18} {t.PlaceLabel,-22} зараз {OblastGeo.Region(p.lat, p.lon),-14} {p.lat:0.00},{p.lon:0.00}  [{t.Id}]");
            }
        }
    }
    Run("Шахед летить по Чернігівщині, потім «на Київщину» — та сама мітка перелітає межу",
        (0, "kpszsu", "🛵 Чернігівщина: ударний БпЛА курсом на Козелець"),
        (4, "kpszsu", "🛵 Ударний БпЛА на Київщину"));
    Run("«з Чернігівщини на Київщину» без мітки — нова біля межі Чернігівщини",
        (0, "kpszsu", "🏍 Реактивний БпЛА з Чернігівщини на Київщину"));
    Run("«з т.о. Криму в бік Миколаївщини»",
        (0, "kudy_letyt", "🛵Новий реактивний БпЛА з т.о.Криму в бік Миколаївщини"),
        (0, "rozvidkaneba", "🛵Новий реактивний БпЛА з т.о.Криму в бік Миколаївщини"));
    Run("«на Київщині» (де, а не куди) — як раніше",
        (0, "UkraineRadar_24_7", "⚠️ Новий реактивний на Київщині з півночі, курсом на Іванків!"),
        (0, "kpszsu", "🏍 Київщина: реактивний БпЛА з півночі курсом на Іванків"));
    Run("Шахед висить на Черкащині, а «на південь Миколаївщини з моря» — нова ціль з моря, чужу не беремо",
        (0, "kpszsu", "🛵 Черкащина: ударний БпЛА на Умань"),
        (3, "kpszsu", "🏍 Реактивні БпЛА на південь Миколаївщини з моря."),
        (3, "raketa_trevoga", "Реактивні БпЛА на південь Миколаївщини з моря"));
    Console.WriteLine("\n── 🇷🇺 Харківський канал: " + CityChannel.RuPlace("Нові Будинки (Харків), Великі Проходи, Швидкісна ціль, Крилата, Старий Салтів, Новоселівка"));
    Console.WriteLine("\n── 🚀 Звідки з'являється нова ракета (найближчий ворожий бік + 15 км)");
    foreach (var (n, la, lo) in new[] { ("Зачепилівка", 49.18, 35.25), ("Берестин", 49.40, 35.17), ("Київ", 50.45, 30.52), ("Одеса", 46.48, 30.73),
                                         ("Львів", 49.84, 24.03), ("Вінниця", 49.23, 28.47), ("Полтава", 49.59, 34.55), ("Запоріжжя", 47.84, 35.14) })
    {
        var e = ThreatTracker.EnemyEdge((la, lo));
        Console.WriteLine(e is { } ep ? $"   {n,-12} ← {ep.lat:0.00},{ep.lon:0.00}  {ThreatGeo.Km((la, lo), ep),4:0} км  ({OblastGeo.Region(ep.lat, ep.lon)}{(OblastGeo.Occupied(ep.lat, ep.lon) ? ", окуп." : "")})" : $"   {n,-12} ← не знайдено");
    }
    Run("Бандероль на Зачепилівку — летить від кордону / окупованої",
        (0, "monitor1654", "Бандероль на Зачепилівку⚠️"),
        (0, "raketa_trevoga", "Харківщина: ⏎ Бандероль на Зачепилівку"),
        (2, "cxidua", "🟠 Бандероль курсом на Зачепиловку"));
    Run("Два шахеди на Житомирщині + «на Київщину» — бере той, що ближче до межі",
        (0, "kpszsu", "🛵 Житомирщина: ударний БпЛА на Коростишів"),
        (0, "kpszsu", "🛵 Житомирщина: ударний БпЛА на Новоград-Волинський"),
        (3, "kpszsu", "🛵 БпЛА з Житомирщини на Київщину"));
    return;
}

// ── 💬 Чат без Telegram (налагодження на тестовій базі):  dotnet run -- chatrelay <url> <secret> [admin-uid]
if (args.Length >= 3 && args[0].Equals("chatrelay", StringComparison.OrdinalIgnoreCase))
{
    new ChatRelay(args[1], args[2], args.Skip(3)).Start();
    await Task.Delay(Timeout.Infinite);
    return;
}

if (args.Length >= 2 && args[0].Equals("audit", StringComparison.OrdinalIgnoreCase))
{
    var times = args.Skip(2).Where(a => a.Contains(':')).Select(TimeSpan.Parse).ToList();
    Audit.Run(args[1], times.Count > 0 ? times[0] : null, times.Count > 1 ? times[1] : null, args.Contains("-v"),
        args.Skip(2).Where(a => a.EndsWith(".jsonl")));
    return;
}

// ── 🔮 Прогноз груп пуску по журналу:   dotnet run -- fcast journal/2026-11-22.jsonl … [-v]
if (args.Length >= 2 && args[0].Equals("fcast", StringComparison.OrdinalIgnoreCase))
{
    ForecastAudit.Run(args.Skip(1).Where(a => !a.StartsWith('-')).OrderBy(f => f).ToList(), args.Contains("-v"));
    return;
}

// ── 📢 Дошка основного каналу на момент [HH:mm] по журналу:   dotnet run -- boardsim journal/2026-11-26.jsonl 19:22
if (args.Length >= 3 && args[0].Equals("boardsim", StringComparison.OrdinalIgnoreCase))
{
    var day = DateTime.Parse(Path.GetFileNameWithoutExtension(args[1]));
    var tr = new ThreatTracker((HomeLat, HomeLon));
    var until = TimeSpan.Parse(args[2]);
    Journal.Drive(args[1], tr, until);
    var act = tr.Active.Where(t => !t.Down && !t.Launch && t.Zone == "UA" && t.Pos is not null).ToList();
    Console.WriteLine(Regex.Replace(BuildOblastPost(act), "<[^>]+>", ""));
    return;
}

// ── 🎯 Полігон: пости → що має вийти → звірка, баги в polygon-bugs.md:   dotnet run -- polygon [файл|тека] [--show] [--out звіт.md]
// ── ✈ Літаки-носії з журналу:   dotnet run -- planes <journal.jsonl|папка> [...]
// Кожен пост → AirFleet; друкує пости, що змінили групи, і самі групи.
if (args.Length >= 2 && args[0].Equals("planes", StringComparison.OrdinalIgnoreCase))
{
    MapWriter.Publisher = null; // нічого не публікуємо
    var files = args.Skip(1).SelectMany(a => Directory.Exists(a) ? Directory.GetFiles(a, "*.jsonl").OrderBy(f => f).ToArray() : new[] { a }).ToList();
    foreach (var f in files)
    {
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(f), out var dd) ? dd.Date : DateTime.Today;
        var lastT = TimeSpan.Zero;
        foreach (var line in File.ReadLines(f))
        {
            if (!line.Contains("\"kind\":\"post\"")) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            var r = doc.RootElement;
            var tt = TimeSpan.Parse(r.GetProperty("t").GetString()!);
            if (tt < lastT - TimeSpan.FromHours(6)) day = day.AddDays(1);
            lastT = tt;
            var at = day + tt;
            var ch = r.GetProperty("ch").GetString() ?? "";
            var text = r.GetProperty("text").GetString() ?? "";
            bool sw = AirFleet.Sweep(at);
            if (AirFleet.Ingest(text, ch, at) || sw)
            {
                Console.WriteLine($"{at:dd.MM HH:mm} @{ch}: {text.Replace("\n", " ⏎ ")[..Math.Min(160, text.Replace("\n", " ⏎ ").Length)]}");
                foreach (var g in AirFleet.Active)
                    Console.WriteLine($"      #{g.Id} {AirFleet.Line(g, at)}  [{(g.PosAt_(at) is { } p ? $"{p.lat:0.00},{p.lon:0.00}" : "—")}{(AirFleet.Near(g, at) ? " на карті" : "")}]");
            }
        }
    }
    return;
}

if (args.Length >= 1 && args[0].Equals("polygon", StringComparison.OrdinalIgnoreCase))
{
    MapWriter.Publisher = null; // полігон нічого не публікує
    var pArgs = args.Skip(1).ToList();
    int oi = pArgs.IndexOf("--out");
    var outPath = oi >= 0 && oi + 1 < pArgs.Count ? pArgs[oi + 1] : "polygon-bugs.md";
    var src = pArgs.Where((a, i) => !a.StartsWith("--") && !(oi >= 0 && i == oi + 1)).FirstOrDefault()
              ?? (Directory.Exists("polygon") ? "polygon" : Path.Combine("src", "Reader", "polygon"));
    int bad = Polygon.RunAll(src, pArgs.Contains("--show"), outPath, LaunchMention, LaunchCount);
    Environment.ExitCode = bad > 0 ? 1 : 0;
    return;
}

// ── Як розібрано один пост (мінус / зникла / балістика / пуск):   dotnet run -- why "текст" ["текст2" …]
if (args.Length >= 2 && args[0].Equals("why", StringComparison.OrdinalIgnoreCase))
{
    foreach (var t in args.Skip(1))
    {
        Console.WriteLine($"{t.Replace("\n", " ⏎ "),-60} → shot={Slang.ShotCount(t)?.ToString() ?? "-"} lost={Slang.LostCount(t)?.ToString() ?? "-"} ball={BallisticAlert.Classify(t)}"
            + $" launch={(LaunchMention(t) ? "так" : "-")} kinds={string.Join(",", ThreatParser.Parse(t).Select(e => e.Kind + ":" + (e.City ?? e.Oblast ?? "?")))}");
        var kyw = KyivMonitor.Analyze(t);
        Console.WriteLine($"   київський монітор: {kyw.Signal} {kyw.Kind} · загроза балістики {(Slang.BallisticThreat(t) ? "так" : "-")} · сирена {(KhBallisticAlarm(kyw) ? "ТАК" : "-")}");
        if (OfficialReports.Parse(t) is { } rep) Console.WriteLine("   звіт ПС: " + rep);
        if (BallisticAlert.Classify(t) == BallisticAlert.Kind.Threat)
            Console.WriteLine($"   балістика: зона {BallisticAlert.Names(BallisticAlert.ScopeOf(Array.Empty<string>(), t))} · пуск {BallisticAlert.SiteOf(t)?.name ?? "?"}");
    }
    return;
}

// ── 🏠 Укриття поруч (як у бота):   dotnet run -- shelters 50.39 30.51
if (args.Length >= 3 && args[0].Equals("shelters", StringComparison.OrdinalIgnoreCase))
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var txt = await Shelters.Near(double.Parse(args[1], CultureInfo.InvariantCulture), double.Parse(args[2], CultureInfo.InvariantCulture));
    Console.WriteLine(Regex.Replace(txt, "<[^>]+>", "") + $"\n({sw.ElapsedMilliseconds} мс)");
    return;
}

// ── 🔁 Прогін журналу через теперішній хаб:   dotnet run -- replay [РРРР-ММ-ДД|файл] [вихід.txt]
if (args.Length >= 1 && args[0].Equals("replay", StringComparison.OrdinalIgnoreCase))
{
    Journal.Replay(args.Length >= 2 ? args[1] : null, args.Length >= 3 ? args[2] : null);
    return;
}

const string BallisticThreatText = "⚠️ Загроза балістики: пуску ще немає, будь ближче до укриття";

// ── Як цілі рухались по журналу (оффлайн):   dotnet run -- trace <journal.jsonl> 17:10 17:25 [фільтр]
// Потоки шахедів із журналів:   dotnet run -- flows journal/2026-10-*.jsonl journal/2026-11-*.jsonl
if (args.Length >= 2 && args[0].Equals("flows", StringComparison.OrdinalIgnoreCase))
{
    Flows.Learn(args.Skip(1).OrderBy(f => f), Path.Combine("src", "Reader", "flows.txt") is var p && Directory.Exists(Path.GetDirectoryName(p)) ? p : "flows.txt");
    return;
}

if (args.Length >= 4 && args[0].Equals("trace", StringComparison.OrdinalIgnoreCase))
{
    Journal.Trace(args[1], TimeSpan.Parse(args[2]), TimeSpan.Parse(args[3]), args.Length >= 5 ? args[4] : null);
    return;
}

// ── Тест «де ціль, а куди летить» (оффлайн):   dotnet run -- course
if (args.Length >= 1 && args[0].Equals("course", StringComparison.OrdinalIgnoreCase))
{
    var tt = new ThreatTracker((HomeLat, HomeLon));
    foreach (var post in new[] {
        "БпЛА на півночі Сумщини, курсом на Полтаву", "Реактивний БпЛА з Сумщини курсом на Полтаву",
        "БпЛА на південному сході Харківщини курсом на Лозову", "Шахед на Полтаву", "Шахед курсом на Миргород",
        "БпЛА на Харків", "Реактивний над Харковом", "Шахед в районі Ірпеня", "Шахед на Умань з Криму", "Реактивний БпЛА в напрямку Львова" })
        foreach (var ev in ThreatParser.Parse(post))
        {
            var t = tt.IngestUa(ev, DateTime.Now)?.Threat;
            if (t is null) { Console.WriteLine($"{post,-56} → (не на карту)"); continue; }
            var rt = TypicalRoutes.ForTarget(t);
            Console.WriteLine($"{post,-56} → {t.PlaceLabel}{(t.Approach is { } ap0 ? $" · мітка за {ThreatGeo.Km(ap0, t.Pos!.Value):0} км від міста" : " · уже там")} ({t.Pos!.Value.lat:0.00},{t.Pos!.Value.lon:0.00})"
                + $" · курс {t.Heading:0}°{(t.HeadingKnown ? " реальний" : " здогадка")}{(t.CourseTo is { } c ? $" на {c.name}" : "")}"
                + $" · маршрут: {(rt is null ? "—" : string.Join(" → ", rt.Skip(1).Select(NearestCity)))}");
        }
    return;
}

// ── ☄ Загроза балістики по журналу (оффлайн):   dotnet run -- ballreplay journal/2026-11-15.jsonl …
// Що підняло б тривогу по областях, а що зняло (відбій / вороже ППО) — без постів і пушів.
if (args.Length >= 2 && args[0].Equals("ballreplay", StringComparison.OrdinalIgnoreCase))
{
    // --posts: ще й що написали б міські канали (сухий прогон, без Telegram)
    bool showPosts = args.Contains("--posts");
    var sims = CityChannel.Known.Select(c => new CityChannel(c, "@sim_" + c.Key, null)).ToList();
    async Task SimPost(CityChannel cc, string? text) { if (text is not null) await cc.Post(text, null, false); }
    foreach (var file in args.Skip(1).Where(a => !a.StartsWith("--")).OrderBy(f => f))
    {
        var day = DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out var dd) ? dd : DateTime.Today;
        Console.WriteLine($"\n═══ {Path.GetFileName(file)} ═══");
        foreach (var line in File.ReadLines(file))
        {
            if (!line.Contains("\"kind\":\"post\"")) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            var r = doc.RootElement;
            var ch = r.GetProperty("ch").GetString() ?? "";
            var text = r.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
            var at = day + TimeSpan.Parse(r.GetProperty("t").GetString() ?? "00:00:00");
            var hs = SourceCatalog.Get(ch);
            var loc = hs is { Tier: not SourceTier.Aggregator } ? hs.Oblasts
                : khChannels.Contains(ch) ? new[] { "Харківська" } : kyChannels.Contains(ch) ? new[] { "Київська" } : Array.Empty<string>();
            var kind = BallisticAlert.Classify(text);
            if (kind == BallisticAlert.Kind.None)
            {
                if (BallisticAlert.Restore(text, at) is { Length: > 0 } up)
                    Console.WriteLine($"{at:HH:mm:ss} 📈 {"ЗНОВУ ПОВНА " + BallisticAlert.Names(up),-48} @{ch}: {text.Replace("\n", " ")[..Math.Min(80, text.Replace("\n", " ").Length)]}");
                continue;
            }
            bool ppo = kind == BallisticAlert.Kind.EnemyPpo;
            var cloc = hs is { Oblasts.Length: > 0 and <= 4 } ? hs.Oblasts : loc; // як наживо: регіональний агрегатор знімає свої області
            var scope = kind == BallisticAlert.Kind.Threat ? BallisticAlert.ScopeOf(loc, text, at) : BallisticAlert.CancelScope(cloc, text);
            var one = text.Replace("\n", " ");
            one = one[..Math.Min(80, one.Length)];
            if (kind == BallisticAlert.Kind.Threat)
            {
                var from = BallisticAlert.SiteOf(text)?.name;
                var fresh = scope.Length > 0 ? BallisticAlert.Raise(scope, from, ch, at, text) : Array.Empty<string>();
                Console.WriteLine($"{at:HH:mm:ss} ☄ {(fresh.Length > 0 ? "ТРИВОГА " + BallisticAlert.Names(fresh) : scope.Length == 0 ? "(області невідомі)" : "(ще діє)"),-48} @{ch}: {one}");
                if (showPosts && fresh.Length > 0) foreach (var cc in sims) await SimPost(cc, cc.BallisticPost(from, fresh, at));
            }
            else if (kind == BallisticAlert.Kind.Lower)
            {
                var low = BallisticAlert.Lower(scope, at);
                Console.WriteLine($"{at:HH:mm:ss} 📉 {(low.Length > 0 ? "ЗНИЖЕНО до 2⭐ " + BallisticAlert.Names(low) : "(нічого не діяло)"),-48} @{ch}: {one}");
            }
            else
            {
                var flown = ppo ? BallisticAlert.FlownIn(scope, at) : Array.Empty<string>();
                var gone = BallisticAlert.Cancel(scope, ppo, at, text);
                if (showPosts)
                    foreach (var cc in sims) await SimPost(cc, BallEndCityPost(cc, ppo, gone, flown, scope, at));
                var gp = gone.Except(flown).ToArray(); var gf = gone.Intersect(flown).ToArray();
                Console.WriteLine($"{at:HH:mm:ss} {(ppo && (gp.Length > 0 || gone.Length == 0) ? "🛡" : "🟢")} {(gone.Length > 0 ? "ЗНЯТО " + BallisticAlert.Names(gone) + (ppo && gf.Length > 0 ? $" (летіла — відбій: {BallisticAlert.Names(gf)})" : "") : "(нічого не діяло)"),-48} @{ch}: {one}  [межі: {(scope.Length == 0 ? "усі" : string.Join(",", scope))}]");
            }
        }
    }
    return;
}

// ── 📈 Історія тривог по районах з журналу (оффлайн):  dotnet run -- arealog [journal] [lat lon]
// Відновлює її, як на сервері при першому запуску, і показує аналітику точки (типово Харків).
if (args.Length >= 1 && args[0].Equals("arealog", StringComparison.OrdinalIgnoreCase))
{
    var dir = args.Length >= 2 ? args[1] : "journal";
    int posts = AreaLog.Backfill(dir);
    double la = args.Length >= 4 ? double.Parse(args[2], CultureInfo.InvariantCulture) : 49.9935;
    double lo = args.Length >= 4 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 36.2304;
    Console.WriteLine($"Постів @{AreaLog.Channel}: {posts}\n");
    Console.WriteLine(Regex.Replace(PlaceStats(la, lo, $"{la:0.###}, {lo:0.###}"), "<[^>]+>", ""));
    foreach (var (s, e, l) in AreaLog.AlarmsAt(la, lo, DateTime.Now.AddDays(-3)))
        Console.WriteLine($"  {s:dd.MM HH:mm} – {e:HH:mm}  {(l == 2 ? "🔴" : "🟡")}  {(e - s).TotalMinutes:0} хв");
    return;
}

// ── 🩹 Закрити дірки журналу в поточній теці (без Telegram; НЕ поруч із живим ридером):  dotnet run -- gapfill
if (args.Length >= 1 && args[0].Equals("gapfill", StringComparison.OrdinalIgnoreCase))
{
    AreaLog.Load();
    Console.WriteLine(await GapFill.Run(DateTime.Now) ? "✅ Дірок немає" : "⚠ Не все дочитано");
    AreaLog.Save();
    return;
}

// ── Тест сленгу (оффлайн): що розуміємо з живих постів.   dotnet run -- slang
if (args.Length >= 1 && args[0].Equals("slang", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("── Пуски і зліт ──");
    foreach (var post in new[] { "Повторные пуски КАБ на Приколотное/Бурлук⚠️", "Пуски КАБ по Сумщині", "Пуск ракет з Ту-95", "Зафіксовано пуск 5 крилатих ракет",
        "Зліт МіГ-31К!", "+ пуски з ще 2 Ту-160 Уже всі борти зробили пуски, очікуємо близько 36 крилатих ракет з усіх бортів.", "+ пуски ще 8 крилатих ракет з самарської області Вже очікуємо 20 крилатих ракет.", "Київщина: Зафіксовано зліт до 5 бортів Ту-160 з аеродрому «Українка». У разі пусків крилатих ракет, орієнтовний час підльоту 10:30", "❗️Очікуємо на пуски крилатих ракет Х-101 з бомбардувальників Ту-160 з 10:00.", "На данний час пусків ракет ще не відмічалось.", "⚪️Відбій ракетної небезпеки", "✈️ 5 бортів Ту-160 після пуску ракет повертаються на аеродром Українка", "При підльоті ракет до кордону буде оголошено ракетну небезпеку у частині областей", "Приблизна візуалізація польоту БпЛА та ракет під час сьогоднішньої атаки. За власними підрахунками 40 шахедів", "08:20 пуски крилатих ракет з самарської області.", "⚠️ Поки відомо про пуски від 12 ракет Час підльоту: Харків, 09:30 Дніпро, 09:50 Київ, 10:30", "МиГ-31К в воздухе", "взлет миг31к", "Пуск Кинджала", "Зліт Ту-95 з Оленьї", "Запуски РСЗО по восточной части области", "Авиация заходит на пуски КАБ по Волчанскому району", "⚠️❗Очікуємо на пуски 8 надзвукових крилатих ракет Х-22/32 з 4х бомбардувальників Ту-22м3. ❗️Найбільша загроза — Київщина.", "✈️У повітрі 4х борти Ту-22М3 в бік пускових йдуть, очікуємо до 8х ракет Х-32 по Наливайківці", "‼️Пуск 8 ракет Х-22 в напрямку Київщини", "🔴 Загроза пусків ракет Х-22 найближчим часом", "‼️✈️В повітрі рф 4х Ту-22М3. Загроза пуску ракет Х-22.", "✈ Зафіксовано зліт 4-х бортів Ту-22М3 із аеродрому \"Оленья\". Існує загроза пусків ракет Х-22/32", "✈ Ту-22М3 на пускових рубежах! Висока вірогідність пусків ракет Х-22/32!", "⚠️🚀 Пуски ракет \"Х-22/32\"." })
    {
        var (head, kind, advice) = Slang.LaunchInfo(post, LaunchCount(post));
        Console.WriteLine($"{(LaunchMention(post) ? "✅" : "··")} {post,-54} → {head} [{kind}]{(Slang.MissileWave(post) is { } wv ? $" хвиля {wv}" : "")} {advice}");
    }
    Console.WriteLine($"хвиля: {Slang.MissileWave("🚀 Сумарно здійснено пуск близько 45-50 крилатих ракет Х-101.")} / {Slang.MissileWave("Загалом у повітрі вже близько 30 ракет")} / {Slang.MissileWave("Попередньо, відбулися пуски ракет Х-101 зТу-160")?.ToString() ?? "—"} / {Slang.MissileWave("з Українки злетіло 5 Ту-160. пуски можливі, вже близько 10 ранку ракети можуть зайти")?.ToString() ?? "—"}");
    Console.WriteLine($"\nМіГ сів: {string.Join(", ", new[] { "МіГ-31К сів", "Відбій по МіГ-31", "Посадка МиГ-31К", "Зліт МіГ-31К" }.Select(p => $"«{p}»={Slang.CarrierLanded(p)}"))}");
    Console.WriteLine("\n── Мінус ──");
    foreach (var post in new[] { "-", "—", "-2", "- 2", "2 мінуса", "обидва мінус", "-1", "-1х.", "мінус", "Минус.", "також мінус", "наче мінус", "Цей мінус.", "Мінус 2", "Мінус 1 🫡", "Мінусяра🫡", "Вже мінус", "Італмас ВПАВ", "Шахеда нема більше", "збили",
        "Кажуть мінус світло на лівому", "Ще відео мінусяри", "Та херня. У меня минус такой что твой покажется не заметным", "-15 на вулиці зараз" })
        Console.WriteLine($"{post,-58} → {(Slang.ShotCount(post) is { } n ? $"збито ×{n}" : "—")}");
    foreach (var post in new[] { "Той що на Долинське – мінус", "Ізюм мінус 2", "На Ізюм мінус 2", "Ізюм - мінус", "по Ізюму мінус", "Нова Дача мінус", "Ізюм -2", "Сумщина — 8х", "ТЕЦ-6", "Проліт на Л-3", "Ізюм - кружляє", "- 2 ударних БПЛА на Ізюм" })
        Console.WriteLine($"{post,-58} → {(Slang.ShotPlace(post) is { } sp ? $"{sp} ×{Slang.ShotPlaceCount(post)}" : "—")}");
    foreach (var post in new[] { "2 новые Р. Шаболды на Краснопавловку", "+2 Р. Шахед курсом на Краснопавловку", "Ещё 1 Р. Шаболда кружит", "БпЛА на Нова Дача", "3 новые шаболды на Изюм", "Реактивний на Ізюм" })
        Console.WriteLine($"{post,-58} → нова={Slang.NewTarget(post)} звичайний={Slang.PlainDrone(post)} зброя={WeaponCatalog.Match(post)?.Name}");
    Console.WriteLine("\n── Тезки: місце в області з поста ──");
    foreach (var (name, obl) in new[] { ("Вишневе", "Житомирська"), ("Пулини", "Житомирська"), ("Вишневе", "Київська"), ("Бровари", "Київська"), ("Київ", "Київська"), ("Гадяч", "Сумська"), ("Новоселівка", "Чернігівська") })
        Console.WriteLine($"{obl}: {name,-14} → {(PlaceFinder.FindIn(name, obl) is { } fi ? $"{fi.name} {fi.lat:0.00},{fi.lon:0.00}" : "нема в області")}; без тезок: {(PlaceFinder.Unique(name) is { } un ? un.name : "—")}");
    Console.WriteLine("\n── Балістика: загроза чи вже летить ──");
    foreach (var post in new[] { "Загроза балістики з Брянська", "❗️Загроза балістики", "Загроза балістичного удару по Київському регіону", "Є попередження про можливий балістичний обстріл", "Додалась балістика з Брянська!", "Загроза пуску балістичних ракет «Іскандер-М»", "балістика", "Балістика на Київ", "Пуск балістики з Брянська", "Швидкісна на Харків!" })
        Console.WriteLine($"{post,-58} → {(Slang.BallisticThreat(post) ? "загроза" : "ЛЕТИТЬ")}");
    foreach (var post in new[] { "наразі без фіксації швидкісних цілей", "Наразі чисто. Без пусків балістичних ракет.", "По балістиці виходів не було, поки все ок", "Сигнал по балістиці скасовано." })
        Console.WriteLine($"{post,-58} → відбій: {ThreatTracker.BallisticClear.IsMatch(post)}");
    Console.WriteLine("\n── Вороже ППО: знімає загрозу балістики? ──");
    foreach (var post in new[] { "Попередньо, працює вороже ППО", "Працює вороже ППО, ми просто уважно", "Робота ворожого ППО", "Відомо про роботу засобів ППО ворога.",
        "Робота ППО в Курську.", "Ймовірно в режимі ворожого ппо", "❕Працює вороже ППО. \n\nНаразі у нас чисто.", "Работает вражеское ПВО", "✅ Наразі пусків немає, схоже працює вороже ППО - уважно до відбою!",
        "🟣 Загроза балістики з Брянська. Увага.\n \nІмовірний пуск балістичних ракет комплексів «Іскандер» / С-400.\nабо робота ворожої ППО С-300.\n\nНе знаходьтесь під відкритим небом — це небезпечно!",
        "Чому оголошують тривогу під час роботи ворожої ППО?\n\n▪️Ракети С-300 та С-400 можуть збивати цілі.", "⏺ Ймовірно, вороже ППО збиває добрі БпЛА над акваторією Чорного моря.\n\nЗагроза триває.",
        "Працює ППО на Салтівці", "Збито ППО 3 шахеди", "Угроза баллистики с Белгорода!", "По балістиці - відбій. Вірогідно, робота ворожого ппо по наших подарунках." })
    {
        var one = post.Replace("\n", " ");
        Console.WriteLine($"{one[..Math.Min(70, one.Length)],-72} → ворожа={Slang.EnemyPpoMention(post)} знімає={Slang.EnemyPpo(post)} загроза={Slang.BallisticMention(post) && Slang.BallisticThreat(post)} відбій={ThreatTracker.BallisticClear.IsMatch(post)}");
    }
    Console.WriteLine("\n── Загроза балістики: яких областей ──");
    foreach (var (post, loc) in new[] { ("🟣 Загроза балістики з Брянська. Увага.", Array.Empty<string>()), ("Загроза балістики з Бєлгорода", Array.Empty<string>()), ("Загроза балістики з Криму", Array.Empty<string>()),
        ("Угроза баллистики!", new[] { "Харківська" }), ("Загроза балістики", new[] { "Київська" }), ("❗️Загроза балістики", Array.Empty<string>()) })
    {
        BallisticAlert.ForgetSite(); // кожен рядок — окрема ситуація (район пуску не «перетікає»)
        Console.WriteLine($"{post,-40} [{string.Join(",", loc)}] → {BallisticAlert.Names(BallisticAlert.ScopeOf(loc, post))}");
    }
    Console.WriteLine("\n── Зникла ──");
    foreach (var post in new[] { "Більше не фіксується", "Не фіксуються⚠️", "✅ Не фіксується", "без подальшої фіксації.", "Цей не фіксується.", "Локаційно не спостерігається", "Також не спостерігається.", "Припинив існування!", "втопили мразоту", "💥 По ній мінус", "Не фіксується по Харкову" })
        Console.WriteLine($"{post,-58} → зникла {Slang.LostCount(post)?.ToString() ?? "—"}, збито {Slang.ShotCount(post)?.ToString() ?? "—"}");
    Console.WriteLine("\n── Хаб: «шахед → мінус → кружляє» ──");
    var dh = new SourceHub();
    var si = SourceCatalog.Get("dnipro_alerts")!;
    var tt = new ThreatTracker((HomeLat, HomeLon));
    var t0 = DateTime.Now;
    int sec = 0;
    foreach (var post in new[] { "Далее Синельникове⚠️", "Реактив на Дніпро", "кружляє містом", "Дніпро все ще червоний 🟥кружляє містом", "2х реактивних кружляють над Дніпром", "Реактивний 🛵 на Павлоград", "Почав кружляти", "Шахед на Самар", "Мінус", "Цей мінус.\n\nРеактив на Кривий Ріг", "2 шахеди на Самар", "-", "-", "Шахед на Кигечовку", "-" })
    {
        var at = t0.AddSeconds(sec += 150);
        var r = dh.Process(si, post, at);
        foreach (var e in r.Confirmed) tt.IngestUa(e.Ev, at, (e.Place, e.Pos.lat, e.Pos.lon));
        foreach (var s in r.Statuses) { if (s.Circling) tt.MarkCircling(s.Pos, s.Kind, at); else tt.MarkShot(s.Pos, s.Kind, s.Shot, at); }
        Console.WriteLine($"{post.Replace("\n", " ⏎ "),-44} → {r.Verdict} {string.Join("; ", r.Confirmed.Select(e => $"{e.Ev.Kind} {e.Place}×{e.Ev.Count}"))}"
            + $"{string.Join("", r.Statuses.Select(s => s.Circling ? " [кружляє]" : $" [мінус {s.Place}]"))}\n     цілі: {string.Join(" | ", tt.Active.Select(x => $"{ThreatTracker.Label(x)} {x.PlaceLabel} · {ThreatTracker.StageLabel(x)}{(x.Orbit ? " 🔄" : "")}"))}");
    }
    Console.WriteLine("\n── Формати ──");
    foreach (var post in new[] { "Руднівка > Суми бандероль", "Ворожба > Бобрик > Комишанка > Гришки рух шах", "Костів > Охтирка пара шахів", "Молодівка > Ромни район реактивний", "БПЛА→Київ", "Новий БПЛА далі→Харків", "Дві бандеролі на Лозову.", "З'явилися дві бандеролі на Самар.", "чотири бандеролі на Петропавлівку", "три дерева на Самар","✈️Харківщина:\n→Харків/околиці (2х кружляє).\n\n✈️Чернігівщина:\n→Чернігів/Мена/Березна (3х).\n→Ріпки/Славутич/Чернігівщина.", "Вільнянськ уважно по БпЛА.", "Звичайний шахед навпроти Коблево 15км від берегу", "реактивний зі сторони Березни до Чернігова.", "Шахед около Ольшан", "Балалайка на Суми", "обидві турби на Дніпро", "Над с.Рівне не встановлений БпЛА" })
        Console.WriteLine($"{post.Replace("\n", " ⏎ ")}\n     → {string.Join("; ", ThreatParser.Parse(SourceHub.Clean(post)).Select(e => $"{e.Kind} {(e.Count > 1 ? $"{e.Count}× " : "")}{e.Oblast}/{e.City}{(Slang.Circling(e.Raw) ? " 🔄" : "")}"))}");
    return;
}

// ── Тест груп пуску (оффлайн): пост про пуск → групи летять типовим маршрутом;
//    справжні цілі поблизу «забирають» дрони з групи.   dotnet run -- launches
if (args.Length >= 1 && args[0].Equals("launches", StringComparison.OrdinalIgnoreCase))
{
    var t0 = DateTime.Now;
    var b = LaunchFeed.ParseLaunch("18:35 по пусках шахедів:\n8 штук реактивних з Орла\n12 штук з Криму\n6 штук Курськ\n10 штук Брянськ")!;
    LaunchGroups.Add(b, t0);
    Console.WriteLine($"Бот, дім ({HomeLat:0.00},{HomeLon:0.00}):\n{AlarmEtaText(HomeLat, HomeLon) ?? "(нічого не летить сюди)"}\n");
    Console.WriteLine("Бот:\n" + string.Join("\n", b.Items.Select(i => $"• {i.Origin} — {i.N}{(i.Reactive ? " (реакт.)" : "")}{LaunchRouteHint(i)}")) + "\n");
    foreach (var h in new[] { 0.0, 1.0, 2.0, 3.0 })
        foreach (var g in LaunchGroups.Active)
        {
            var p = g.PosAt(t0.AddHours(h));
            var (along, pass) = TypicalRoutes.Closest(g.Route, (HomeLat, HomeLon));
            Console.WriteLine($"+{h:0} год  {g.Origin,-6}{(g.Reactive ? " реакт." : "       ")} ×{g.Left,-3} {g.Via,-9} → ({p.lat:0.00},{p.lon:0.00})"
                + $" · біля {NearestCity(p)} · маршрут {g.LengthKm:0} км · до дому ~{along / g.Kmh / 0.85:0.0} год (повз за {pass:0} км)");
        }
    // Справжні цілі там, де мала б бути група з Криму через 2 год → забирають з неї.
    var crimea = LaunchGroups.Active.First(g => g.Origin == "Крим");
    LaunchGroups.Absorb(crimea.PosAt(t0.AddHours(2)), 5, t0.AddHours(2));
    Console.WriteLine($"\nПісля 5 справжніх цілей біля розрахункової точки кримської групи: ×{LaunchGroups.Active.FirstOrDefault(g => g.Origin == "Крим")?.Left}");
    Console.WriteLine("\nМаршрути справжніх цілей (без курсу):");
    foreach (var (name, p) in new[] { ("Чернігів", (51.49, 31.29)), ("Шостка", (51.87, 33.48)), ("Славутич", (51.52, 30.72)), ("Іванків", (50.93, 29.90)), ("Коростень", (50.95, 28.64)),
                                      ("Суми", (50.91, 34.80)), ("Полтава", (49.59, 34.55)), ("Миколаїв", (46.97, 32.0)), ("Житомир", (50.25, 28.66)), ("Бровари", (50.51, 30.79)),
                                      ("Одеса", (46.48, 30.73)), ("Б.-Дністровський", (46.19, 30.35)), ("Ізмаїл", (45.35, 28.84)) })
        Console.WriteLine($"  {name,-9} → {(TypicalRoutes.FromPosition(p, null, false) is { } r ? string.Join(" → ", r.Skip(1).Select(NearestCity)) : "— (далі маршруту нема)")}");
    // Відомий курс на захід з Одещини — не далі кордону (раніше +150 км — у Молдову/Румунію).
    foreach (var (name, p, h) in new[] { ("Чернігів→Зх", (51.49, 31.29), 272.0), ("Славутич→Пд", (51.52, 30.72), 190.0), ("Славутич→ПдЗх", (51.52, 30.72), 255.0), ("Одеса→Зх", (46.48, 30.73), 270.0), ("Ізмаїл→Пн", (45.35, 28.84), 0.0), ("Рені→Зх", (45.46, 28.28), 270.0) })
        Console.WriteLine($"  {name,-9} курс {h:0}° → {(TypicalRoutes.FromPosition(p, h, true) is { } r ? $"до ({r[^1].lat:0.00},{r[^1].lon:0.00}), {TypicalRoutes.LengthKm(r):0} км, в Україні: {OblastGeo.InUkraine(r[^1].lat, r[^1].lon)}" : "— (одразу кордон)")}");
    return;
}
// «→ на Київ, біля тебе ~через 1,5 год» — куди типово йде група з цього місця пуску (оцінка).
// [personal] — лише для власного пушу: «біля тебе» рахується від дому власника сервера. У канал — без цього.
string LaunchRouteHint(LaunchItem i, bool personal = false)
{
    var branches = TypicalRoutes.Branches(i.Origin);
    if (branches.Count == 0) return "";
    var near = branches.Select(b => (b.via, c: TypicalRoutes.Closest(b.route, tracker.Home)))
                       .Where(x => x.c.passKm <= 60).OrderBy(x => x.c.alongKm).ToList();
    if (personal && near.Count > 0)
    {
        double hours = near[0].c.alongKm / ((i.Reactive ? 500 : 185) * 0.85);
        return $" → {near[0].via}, біля тебе ~через {(hours < 1 ? $"{hours * 60:0} хв" : $"{hours:0.#} год")} (оцінка)";
    }
    return branches.Count > 1 ? " → типово через Славутич: на Київ або на захід" : $" → типово {branches[0].via}";
}
string NearestCity((double lat, double lon) p) =>
    Cities.All.Take(400).MinBy(c => ThreatGeo.Km((c.lat, c.lon), p)) is var c && ThreatGeo.Km((c.lat, c.lon), p) < 60 ? c.name : $"({p.lat:0.0},{p.lon:0.0})";

// ── Тест хаба джерел (оффлайн, без Telegram і без запису в Firebase):
//    dotnet run -- sources <файл>   формат: «##### @канал» + пости через «---»
if (args.Length >= 2 && args[0].Equals("sources", StringComparison.OrdinalIgnoreCase))
{
    RunSourcesDemo(args[1]);
    return;
}

// ── Тест парсера пусків (оффлайн):  dotnet run -- launchtest <файл>  (пости через порожній рядок)
if (args.Length >= 2 && args[0].Equals("launchtest", StringComparison.OrdinalIgnoreCase))
{
    foreach (var post in File.ReadAllText(args[1]).Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
    {
        var head = post.Replace("\n", " ⏎ "); Console.WriteLine("\n▶ " + (head.Length > 90 ? head[..90] : head));
        if (LaunchFeed.ParseLaunch(post) is { } b)
            Console.WriteLine($"   🚀 пуск ~{b.Total} о {b.When ?? "?"}: " + string.Join(", ", b.Items.Select(i => $"{i.Origin} {i.N}{(i.Reactive ? "р" : "")}")));
        else if (LaunchFeed.ParseAirborne(post) is int a) Console.WriteLine($"   🛸 у повітрі ~{a}");
        else Console.WriteLine("   · не пуск/оцінка");
    }
    return;
}

// ── Генерація звуку «ПРИЛІТ НАД ДОМОМ» у ассети застосунку:  dotnet run -- gensound
// Пише siren_impact.wav тим самим синтезом, що й у боті — щоб звук збігався.
if (args.Length >= 1 && args[0].Equals("gensound", StringComparison.OrdinalIgnoreCase))
{
    var sounds = new (string name, byte[] data)[]
    {
        ("siren_impact.wav", SirenSound.BuildImpactHome()),
        ("siren_nuclear.wav", SirenSound.BuildNuclear()),
    };
    foreach (var dir in new[] { "../../app/assets", "app/assets" })
        if (Directory.Exists(dir))
            foreach (var (name, data) in sounds)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllBytes(p, data);
                Console.WriteLine($"🔊 Записав {Path.GetFullPath(p)} ({data.Length} байт)");
            }
    return;
}

// ── Харьковский монитор (оффлайн):  dotnet run -- kh [район] [файл] ──────────
if (args.Length >= 1 && args[0].Equals("kh", StringComparison.OrdinalIgnoreCase))
{
    var district = args.Length >= 2 ? args[1] : "Салтівський";
    RunKharkivDemo(args.Length >= 3 ? args[2] : "kharkiv_samples.txt", district);
    return;
}

// ── Симуляция живой тревоги на сэмплах СО ЗВУКОМ:  dotnet run -- sim [район] ──
if (args.Length >= 1 && args[0].Equals("sim", StringComparison.OrdinalIgnoreCase))
{
    RunKharkivSim(args.Length >= 2 ? args[1] : "Салтівський", "kharkiv_samples.txt");
    return;
}

// ── Киевский монитор (оффлайн):  dotnet run -- ky [файл] ────────────────────
if (args.Length >= 1 && args[0].Equals("ky", StringComparison.OrdinalIgnoreCase))
{
    RunKyivDemo(args.Length >= 2 ? args[1] : "kyiv_samples.txt");
    return;
}

// ── Все звуки сирены по типам (оффлайн):  dotnet run -- sounds ──────────────
if (args.Length >= 1 && args[0].Equals("sounds", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("🔊 Звуки тривоги по типах (тримай гучність):\n");
    var demo = new (ThreatKind kind, string name)[]
    {
        (ThreatKind.Ballistic, "Балістика — швидкі панічні пік-пік"),
        (ThreatKind.Missile,   "Ракета/Циркон — середні"),
        (ThreatKind.Kab,       "КАБ — низькі важкі"),
        (ThreatKind.Drone,     "Шахед/БпЛА — класичні"),
        (ThreatKind.Aviation,  "Авіація — низькі"),
    };
    foreach (var (kind, name) in demo)
    {
        Console.WriteLine($"  {ThreatParser.Icon(kind)} {name}");
        SirenNotifier.Play(kind, urgent: false, clear: false);
        Thread.Sleep(4200); // дать мотиву доиграть
    }
    Console.WriteLine("  ✅ Відбій — спокійний акорд");
    SirenNotifier.Play(ThreatKind.Drone, urgent: false, clear: true);
    Thread.Sleep(1900);
    Console.WriteLine("\n✅ Готово. Скажи, який звук підкрутити.");
    return;
}

// ── ДЕМО карты всей Украины стрелками (оффлайн):  dotnet run -- uamap ────────
// Прогоняет типичные посты @raketa_trevoga через парсер и рисует стрелки по стране.
if (args.Length >= 1 && args[0].Equals("uamap", StringComparison.OrdinalIgnoreCase))
{
    // Можно передать файл с РЕАЛЬНЫМ постом:  dotnet run -- uamap post.txt
    if (args.Length >= 2 && File.Exists(args[1]))
    {
        var real = File.ReadAllText(args[1]);
        int drawn = 0;
        foreach (var ev in ThreatParser.Parse(real)) if (tracker.IngestUa(ev, DateTime.Now) is not null) drawn++;
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        Console.WriteLine($"🗺  Карта з твого поста: {Path.GetFullPath(MapPath)}");
        Console.WriteLine($"   Намальовано цілей: {tracker.Active.Count} (розпізнано рядків: {drawn}).");
        foreach (var t in tracker.Active)
            Console.WriteLine($"   • {ThreatTracker.Label(t)} → {t.LastPlace}  ×{t.Amount}  ({t.DistKm:0} км від дому)");
        return;
    }
    // Демо: реальний формат зведення (області без двокрапки, дрібні міста → фолбэк у центр області).
    var post = """
Чернігівщина
2 БпЛА на Славутич

Київщина
1 реактивний БпЛА на Васильків повз Борову

Черкащина
1 реактивний БпЛА на Черкаси

Дніпропетровщина
1 реактивний БпЛА на Тернівку
1 реактивний БпЛА на Губиниху
1 реактивний БпЛА на Царичанку
1 БпЛА на Софіївку

Полтавщина
1 реактивний БпЛА на Нові Санжари
1 реактивний БпЛА на Семенівку

Харківщина
1 реактивний БпЛА на Харків
1 реактивний БпЛА на Нову Водолагу

Миколаївщина
1 реактивний БпЛА на Трихати
2 реактивні БпЛА на Врадіївку
""";
    foreach (var ev in ThreatParser.Parse(post))
        tracker.IngestUa(ev, DateTime.Now);
    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
    Console.WriteLine($"🗺  Карта всієї України зі стрілками: {Path.GetFullPath(MapPath)}");
    Console.WriteLine($"   Намальовано цілей: {tracker.Active.Count}. Відкрий у браузері.");
    Console.WriteLine("   Стрілки: короткі — шахед/БпЛА, довгі — ракети/балістика; напрям — куди летить.");
    return;
}

// ── Тест настоящего ИИ (Claude) на сэмпле:  dotnet run -- ai ─────────────────
if (args.Length >= 1 && args[0].Equals("ai", StringComparison.OrdinalIgnoreCase))
{
    if (advisor is null)
    {
        Console.WriteLine("❌ Немає ключа ІІ. Додай у secrets.local.txt рядок:  ai_api_key=sk-ant-...");
        Console.WriteLine("   (модель за бажанням: ai_model=claude-opus-5  або дешевша  claude-haiku-4-5)");
        return;
    }
    // Реалистичная обстановка: несколько целей по стране + близкая к дому.
    foreach (var p in new[] { "Шахед курсом на Циркуни", "Ракета на Полтаву", "2 БпЛА на Суми" })
        if (p.Contains("Циркун")) tracker.Ingest(KharkivMonitor.Analyze(p, MyDistrict), "Харків", DateTime.Now);
        else foreach (var ev in ThreatParser.Parse(p)) tracker.IngestUa(ev, DateTime.Now);

    Console.WriteLine("🤖 Надсилаю обстановку в ІІ...\n");
    Console.WriteLine(BuildSituation());
    var reply = await advisor.Analyze(BuildSituation());
    if (reply is not null)
    {
        MapWriter.AiText = reply; MapWriter.AiAt = DateTime.Now;
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        Ui.Line(ConsoleColor.Magenta, "🤖 Відповідь ІІ:\n" + reply);
        Console.WriteLine($"\n🗺  map.html оновлено — дивись вкладку ШІ: {Path.GetFullPath(MapPath)}");
    }
    else Console.WriteLine("❌ ІІ не відповів — перевір ключ/мережу (помилка вище).");
    return;
}

// ── Статистика тревог из alarms.csv (оффлайн):  dotnet run -- stats ─────────
if (args.Length >= 1 && args[0].Equals("stats", StringComparison.OrdinalIgnoreCase))
{
    RunStats("alarms.csv");
    return;
}

// ── ДЕМО жизненного цикла угрозы со звуком и картой:  dotnet run -- track ────
// Проигрывает весь путь шахеда к твоему району: далёкие редкие «пики» → чаще →
// вой на подлёте → взрыв → отбой. Параллельно пишет map.html — открой в браузере.
if (args.Length >= 1 && args[0].Equals("track", StringComparison.OrdinalIgnoreCase))
{
    var mapFull = Path.GetFullPath(MapPath);
    Console.WriteLine("🎬 Демо: шахед летить на твій район. Звук + карта.\n");
    Console.WriteLine($"🗺  Відкрий у браузері:  {mapFull}");
    Console.WriteLine("    (сторінка сама оновлюється кожні 3 сек)\n");
    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
    Thread.Sleep(1500);

    void Step(string channel, string post, int pings, int pingGapMs)
    {
        var e = KharkivMonitor.Analyze(post, MyDistrict);
        var up = tracker.Ingest(e, "Харків", DateTime.Now);
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        var note = up?.Note ?? "(пропущено)";
        Ui.Line(ConsoleColor.White, $"📨 {channel}: «{post}»");
        Ui.Line(ConsoleColor.Yellow, $"    → {note}");
        if (up is { } u && u.Threat.Stage == TrackStage.Approaching)
            for (int i = 0; i < pings; i++) { SirenSound.PlayStage(TrackSound.Ping, u.Threat.Kind); Thread.Sleep(pingGapMs); }
        else if (up is { } u2)
        {
            SirenSound.PlayStage(u2.Sound, u2.Threat.Kind);
            Thread.Sleep(3200);
        }
        Console.WriteLine();
    }

    Step("@truexakharkiv", "Шахед курсом на Циркуни",        pings: 3, pingGapMs: 900); // ~9 км, рідко
    Step("@tlknewsua",     "Шахед над Питомником",           pings: 4, pingGapMs: 450); // ~5 км, частіше
    Step("@kharkivlife",   "Шахед над Салтівським районом!", pings: 0, pingGapMs: 0);   // над нами — вой
    Step("@truexakharkiv", "Вибух у Салтівському районі!",   pings: 0, pingGapMs: 0);   // приліт — взрыв

    Ui.Line(ConsoleColor.Green, "✅ Відбій по місту.");
    tracker.Sweep("Харків");
    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
    SirenSound.Play(ThreatKind.Drone, urgent: false, clear: true);
    Thread.Sleep(2000);
    Console.WriteLine($"\n🗺  Карта: {mapFull}\n✅ Демо завершено. Так само працюватиме наживо.");
    return;
}

// ── GPS → район (оффлайн):  dotnet run -- geo <широта> <долгота> ─────────────
//   пример:  dotnet run -- geo 50.05 36.30   → Салтівський
if (args.Length >= 3 && args[0].Equals("geo", StringComparison.OrdinalIgnoreCase)
    && double.TryParse(args[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var gLat)
    && double.TryParse(args[2], NumberStyles.Any, CultureInfo.InvariantCulture, out var gLon))
{
    var (name, km) = GeoLocate.Nearest(gLat, gLon);
    if (km > 15)
        Console.WriteLine($"📍 {gLat}, {gLon} → схоже, поза Харковом (~{km:0} км до найближчого району). Обери місто вручну.");
    else
        Console.WriteLine($"📍 {gLat}, {gLon} → твій район: {name}  (~{km:0.0} км до центру району)");
    return;
}

// ── Міські канали (оффлайн, до входу в Telegram) ─────────────────────────────
//   dotnet run -- channeltest kyiv|kharkiv   — тестовий пост (карта з міським логотипом)
//   dotnet run -- channelsetup kyiv|kharkiv  — аватар + опис + перевірка прав бота
//   dotnet run -- citysim kyiv|kharkiv       — сухий прогон *_samples.txt: що пішло б у канал
if (args.Length >= 2 && args[0].ToLowerInvariant() is "channeltest" or "channelsetup")
{
    if (CityChannel.Find(args[1]) is not { } cityInfo) { Console.WriteLine($"❌ Невідоме місто «{args[1]}». Є: kyiv, kharkiv"); return; }
    var cn = SecretOpt($"telegram_channel_{cityInfo.Key}");
    var ct = SecretOpt($"telegram_channel_{cityInfo.Key}_bot_token") ?? SecretOpt("telegram_channel_bot_token");
    if (string.IsNullOrWhiteSpace(ct) || string.IsNullOrWhiteSpace(cn))
    {
        Console.WriteLine($"❌ Немає telegram_channel_{cityInfo.Key}=@... (або токена telegram_channel_bot_token) у secrets.local.txt");
        return;
    }
    if (args[0].Equals("channelsetup", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine($"🛠 Оформлення {cn} ({cityInfo.Name})...\n");
        var todo = await CityChannel.Setup(ct!, cn!, cityInfo, CityChannel.FindDesign($"{cityInfo.Key}_avatar.png"));
        Console.WriteLine(todo.Count == 0 ? "\n✅ Все гаразд: бот має потрібні права, аватар і опис стоять."
            : "\n📋 Що зробити руками в Telegram:\n" + string.Join("\n", todo.Select(t => "  • " + t)));
        return;
    }
    var cc = new CityChannel(cityInfo, cn!, new ChannelPoster(ct!, cn!));
    Console.WriteLine($"📢 Тестовий пост у {cn} ({cityInfo.Name}) ...");
    var cpng = await BuildCityMap(cc);
    var cid = await cc.Post(cityInfo.Ru
        ? $"🔔 <b>Тест WarAlarm {H(cityInfo.Title)}</b>\nЗдесь будут тревога и отбой по городу, цели возле города и данные локальных мониторов.\n\n{cc.Foot}"
        : $"🔔 <b>Тест WarAlarm {H(cityInfo.Title)}</b>\nТут будуть тривога й відбій по місту, цілі біля міста та дані локальних моніторів.\n\n{cc.Foot}", cpng, silent: true);
    Console.WriteLine(cid is null ? "❌ Не надіслано — див. помилку вище (бот адмін у каналі? є право «Публікувати»?)"
        : $"✅ Надіслано (id {cid}){(cpng is null ? ", лише текст — карта не згенерувалась" : ": карта + текст")}.");
    return;
}
if (args.Length >= 2 && args[0].Equals("citysim", StringComparison.OrdinalIgnoreCase))
{
    if (CityChannel.Find(args[1]) is not { } cityInfo) { Console.WriteLine($"❌ Невідоме місто «{args[1]}». Є: kyiv, kharkiv"); return; }
    await RunCitySim(cityInfo, args.Length >= 3 ? args[2] : $"{cityInfo.Key}_samples.txt");
    return;
}

// ── Тестовий пост у канал з картою (оффлайн):  dotnet run -- channeltest ─────
if (args.Length >= 1 && args[0].Equals("channeltest", StringComparison.OrdinalIgnoreCase))
{
    var ct = SecretOpt("telegram_channel_bot_token");
    var cn = SecretOpt("telegram_channel");
    if (string.IsNullOrWhiteSpace(ct) || string.IsNullOrWhiteSpace(cn))
    {
        Console.WriteLine("❌ Немає telegram_channel_bot_token / telegram_channel у secrets.local.txt");
        return;
    }
    Console.WriteLine($"📢 Тестовий пост у {cn} ...");
    var png = await BuildBotMapPng(channel: true);
    var poster = new ChannelPoster(ct!, cn!);
    await poster.Post(
        "🔔 <b>Тест WarAlarm</b> — карта загроз\n🔴 повітряна тривога · 🟡 жовтий рівень · силуети — цілі\n\n<i>🤖 WarAlarm · дані приблизні</i>",
        png);
    Console.WriteLine(png is null ? "⚠ карта не згенерувалась (надіслано лише текст)." : "✅ Надіслано: карта + текст.");
    return;
}

// qrtest: як виглядає QR входу (офлайн)
if (args.Length >= 1 && args[0].Equals("qrtest", StringComparison.OrdinalIgnoreCase))
{ Console.Write(TgLogin.Render(args.Length > 1 ? args[1] : "tg://login?token=" + new string('A', 48))); return; }

using var client = await TgLogin.Connect(Config);
var me = client.User;
Console.WriteLine($"✅ Вошли как: {me.first_name} {me.last_name} (@{me.username})\n");

// 🌙 Збирати підсумок ночі — по одному (спільні BallLog / канали звітів; Telegram лімітує історію).
var nightGate = new SemaphoreSlim(1, 1);
NightMaps? nightMaps = null; // карти ночі на замовлення застосунку (nightMaps/req → nightMaps/img)

// 💬 Чат застосунку: сервер — єдиний, хто публікує (перевірка 13+, ключ пристрою, ліміти, модерація).
if (!string.IsNullOrWhiteSpace(fbSecret) && !(args.Length >= 1 && args[0].Equals("nightbatch", StringComparison.OrdinalIgnoreCase)))
{
    var chatAdmins = (SecretOpt("chat_admins") ?? cfg.GetValueOrDefault("chat_admins") ?? "")
        .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
    // chat_kids=<ID телефону дитини> — дозвіл батьків на чат до 13 років (ID — на екрані «Чат — з 13 років»).
    var chatKids = (SecretOpt("chat_kids") ?? cfg.GetValueOrDefault("chat_kids") ?? "")
        .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
    new ChatRelay(fbUrl, fbSecret, chatAdmins, chatKids).Start();
    // «Підсумки» в застосунку: та сама карта, що й у бота, — за вибраний період. До 3 діб — з історії каналів
    // (як ранкова ніч), довше (до 31 дня) — з журналу постів сервера (journal/*.jsonl).
    nightMaps = new NightMaps(fbUrl, fbSecret, async (f, t) =>
    {
        if (t - f > NightMaps.TelegramSpan)
        {
            var files = Enumerable.Range(0, (int)(t.Date - f.Date).TotalDays + 1)
                .Select(i => Path.Combine("journal", $"{f.Date.AddDays(i):yyyy-MM-dd}.jsonl")).Where(File.Exists).ToList();
            if (files.Count == 0) throw new Exception("журналу за період немає");
            var jd = NightSummary.FromJournalOfficial(files, f, t);
            return (MapImage.RenderNight(jd), NightSummary.Caption(jd, html: false));
        }
        var r = await BuildNight(f, t, publishState: false);
        return (r.png, r.plain);
    });
    if (!(args.Length >= 1 && args[0].Equals("nightrange", StringComparison.OrdinalIgnoreCase))) nightMaps.Start();
}

// ── 🌙 Пакетна генерація ночей:  dotnet run -- nightbatch [YYYY-MM-DD-from] [YYYY-MM-DD-to]
if (args.Length >= 1 && args[0].Equals("nightbatch", StringComparison.OrdinalIgnoreCase))
{
    var fromDate = args.Length >= 2 && DateTime.TryParseExact(args[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d1)
        ? d1.Date : new DateTime(2026, 10, 13);
    var toDate = args.Length >= 3 && DateTime.TryParseExact(args[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2)
        ? d2.Date : DateTime.Now.Date;

    Console.WriteLine($"🌙 Генерація архіву ночей з {fromDate:dd.MM.yyyy} по {toDate:dd.MM.yyyy}...\n");
    await BatchGenerateNights(fromDate, toDate);
    return;
}

// ── 🌙 Генерація власного інтервалу:  dotnet run -- nightrange "2026-10-20 18:00" "2026-10-21 08:00"
if (args.Length >= 3 && args[0].Equals("nightrange", StringComparison.OrdinalIgnoreCase))
{
    if (DateTime.TryParse(args[1], out var rFrom) && DateTime.TryParse(args[2], out var rTo))
    {
        Console.WriteLine($"🌙 Генерація періоду {rFrom:dd.MM.yyyy HH:mm} → {rTo:dd.MM.yyyy HH:mm}...\n");
        var (png, html, plain, d) = await BuildNight(rFrom, rTo);
        SaveNightArchive(d, png, isCustom: true);
        Console.WriteLine($"✅ Готово!\n\n{plain}");
    }
    return;
}

// Час останньої будь-якої активності від Telegram (апдейт або keepalive). Сторож нижче
// стежить за ним: якщо зв'язок «завмер» — примусово перепідключаємось. Це рятує від
// тихого зависання, коли сокет обірвався, а пасивний слухач не переконектився (баг 12.09).
var lastTgActivity = DateTime.Now;

// ── Каналы оповещения: консоль + сирена (Windows) + push на телефон (ntfy) ────
var notifiers = new List<INotifier> { new ConsoleNotifier() };
if (OperatingSystem.IsWindows()) notifiers.Add(new SirenNotifier());
var ntfyTopic = SecretOpt("ntfy_topic");
MapWriter.Config = MapWriter.Config! with { Ntfy = !string.IsNullOrWhiteSpace(ntfyTopic) };
if (!string.IsNullOrWhiteSpace(ntfyTopic))
{
    notifiers.Add(new NtfyNotifier(ntfyTopic));
    Console.WriteLine($"📲 Push ВКЛ → ntfy topic «{ntfyTopic}». Подпишись на него в приложении ntfy.\n");
}
else
    Console.WriteLine("📲 Push ВЫКЛ. Чтобы телефон звонил — добавь строку  ntfy_topic=...  в secrets.local.txt\n");

// ── Telegram-бот: підписка /start, /status, авто-сповіщення підписникам ───────
var botToken = SecretOpt("telegram_bot_token");
// 📈 Історія тривог по районах (аналітика «моїх місць» у застосунку й боті).
AreaLog.Start(() => MapWriter.Publisher);
GapFill.Start(); // 🩹 дірки після простою сервера
TargetLog.Start(() => MapWriter.Publisher); // 🎯 усі типи цілей за днями — мапа «Підсумків»

if (!string.IsNullOrWhiteSpace(botToken))
{
    var features = new BotFeatures(
        StatusAt: StatusAt,
        RiskAt: RiskAt,
        AlarmAt: AlarmAt,
        PpoCleared: (la, lo) => BallisticAlert.PpoCleared(la, lo, DateTime.Now),
        Stars: StarsAt,
        MapPng: (lat, lon, name) => name.Length == 0 ? BuildBotMapPng(channel: true) : BuildBotMapPng(at: (lat, lon), name: name),
        Ai: BuildBotAi,
        Stats: PlaceStats,
        Alerts: BuildBotAlertsAt,
        Night: async () => { var (from, to) = NightSummary.Window(DateTime.Now); var r = await BuildNight(from, to); return (r.png, r.html); },
        Sources: BuildSourcesText,
        Outlook: () =>
        {
            var ev = EveningOutlook.EveningOf(DateTime.Now);
            if (!EveningOutlook.Has(ev)) return null;
            var lines = EveningOutlook.Lines(LaunchedTonight(DateTime.Now));
            return lines.Count == 0 ? null : $"<b>{H(EveningOutlook.Title(ev))}</b>\n\n{H(string.Join("\n", lines))}\n\n<i>За оцінками моніторів — прогноз, а не факт.</i>\n{ChannelFoot()}";
        },
        TargetsNear: TargetsNear,
        TargetInfo: TargetInfo);
    Shelters.Warmup(); // 🏠 файл укриттів — у пам'ять заздалегідь
    var bot = new TelegramBot(botToken, features);
    _ = bot.RunAsync();                 // команди + персональні тривоги по місту
    Console.WriteLine($"🤖 Telegram-бот ВКЛ (підписників: {bot.SubscriberCount}). Напиши боту /start у Telegram.\n");
}
else
    Console.WriteLine("🤖 Telegram-бот ВИКЛ. Додай  telegram_bot_token=...  у secrets.local.txt (токен від @BotFather).\n");

// ── Новинний канал (ОКРЕМИЙ бот) + офіційні тривоги в API ────────────────────
var channelToken = SecretOpt("telegram_channel_bot_token");
var channelName = SecretOpt("telegram_channel");
ChannelPoster? channelPoster =
    (!string.IsNullOrWhiteSpace(channelToken) && !string.IsNullOrWhiteSpace(channelName))
        ? new ChannelPoster(channelToken!, channelName!) : null;
if (channelPoster is not null)
    Console.WriteLine($"📢 Новинний канал ВКЛ → {channelName} (вся Україна, виділення Київ/Харків/Дніпро).\n");
else
    Console.WriteLine("📢 Канал ВИКЛ. Додай  telegram_channel_bot_token=...  і  telegram_channel=@name  у secrets.local.txt.\n");
// 🏙 Міські канали (Київ, Харків): поруч з основним, кожен — свій ChannelPoster.
var cityChannels = new List<CityChannel>();
foreach (var c in CityChannel.Known)
{
    var cName = SecretOpt($"telegram_channel_{c.Key}");
    var cToken = SecretOpt($"telegram_channel_{c.Key}_bot_token") ?? channelToken;
    if (string.IsNullOrWhiteSpace(cName) || string.IsNullOrWhiteSpace(cToken))
    {
        Console.WriteLine($"📢 Канал {c.Name} ВИКЛ. Додай  telegram_channel_{c.Key}=@name  у secrets.local.txt.");
        continue;
    }
    cityChannels.Add(new CityChannel(c, cName!, new ChannelPoster(cToken!, cName!)));
    bool watched = c.Key == "kyiv" ? WatchKyiv : WatchKharkiv;
    Console.WriteLine($"📢 Канал {c.Name} ВКЛ → {cName} (тривога/відбій, цілі біля міста, локальні монітори{(c.Key == "kyiv" ? ", світло" : "")})."
        + (watched ? "" : $"\n   ⚠ watch_{c.Key}=false у settings.local.txt — локальних моніторів {c.Name} не буде, лише тривоги й дошка."));
}
Console.WriteLine();
// 📢 Канали для сайту (кнопка «🔔 WarAlarm у Telegram»): лише публічні @-імена.
static string? PublicHandle(string? h) => h is { } x && System.Text.RegularExpressions.Regex.Match(x.Trim(), @"^@?([A-Za-z][A-Za-z0-9_]{4,31})$") is { Success: true } m ? m.Groups[1].Value : null;
if (channelPoster is not null && PublicHandle(channelName) is { } mainH) MapWriter.Channels.Add(("main", "Вся Україна", mainH));
foreach (var cc in cityChannels)
    if (PublicHandle(cc.Handle) is { } ch) MapWriter.Channels.Add((cc.Key, cc.Name, ch));
CityChannel? CityOf(string zone) => cityChannels.FirstOrDefault(c => c.Name == zone);
// Денні лічильники для авто-зведення в канал (оголошення тривог по областях
// + помічені цілі за типом/місцем). Накопичуються в циклах, скидаються після зведення.
// ✏️ Правки постів: канали дописують «UPD: не фіксується / впав / мінус» у той самий пост, а не новим —
// раніше ми правок не бачили, і ціль висіла на карті (28.11: «Далее Ч. Лозовая ⏎ Upd, Не фиксируется»).
// (канал, id поста) → текст і цілі, які він поставив.
var postMemo = new Dictionary<(string ch, int id), (string text, List<((double lat, double lon) pos, ThreatKind kind)> marks, DateTime at)>();
var dayRed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
var daySeen = new HashSet<string>();
// Лічильники зведення за добу переживають перезапуск (оновлення сервера): раніше після кожного оновлення
// зведення о 09:00 показувало лише те, що було після нього («Тривог по областях: 1» за всю добу, 27.11).
DateTime DigestDay(DateTime t) => t.Hour >= 9 ? t.Date : t.Date.AddDays(-1);
try
{
    if (File.Exists("digest_state.json"))
    {
        using var dj = System.Text.Json.JsonDocument.Parse(File.ReadAllText("digest_state.json"));
        var root = dj.RootElement;
        if (root.GetProperty("day").GetString() == DigestDay(DateTime.Now).ToString("yyyy-MM-dd"))
        {
            foreach (var p in root.GetProperty("red").EnumerateObject()) dayRed[p.Name] = p.Value.GetInt32();
            foreach (var x in root.GetProperty("seen").EnumerateArray()) daySeen.Add(x.GetString() ?? "");
        }
    }
}
catch (Exception ex) { Console.Error.WriteLine("⚠ digest_state: " + ex.Message); }
void SaveDigestState()
{
    try
    {
        List<string> seen; Dictionary<string, int> red;
        lock (daySeen) seen = daySeen.ToList();
        lock (dayRed) red = new(dayRed);
        File.WriteAllText("digest_state.json", System.Text.Json.JsonSerializer.Serialize(new
        { day = DigestDay(DateTime.Now).ToString("yyyy-MM-dd"), red, seen }));
    }
    catch (Exception ex) { Console.Error.WriteLine("⚠ digest_state save: " + ex.Message); }
}
var ppoSeen = new Dictionary<string, DateTime>(); // зона → коли востаннє згадали роботу ППО
DateTime? nuclearUntil = null; // ☢️ доки активна радіаційна/ядерна небезпека (30 хв від згадки)
DateTime? lastLaunch = null;   // 🚀 коли востаннє попереджали про пуски (щоб не спамити)
DateTime lastBallNews = DateTime.MinValue; // ☄ новинний канал: загроза балістики не частіше разу на 5 хв
// ☄ Основний канал: одна загроза — один пост (нові області дописуємо правкою), а «вороже ППО» / відбій
// за кілька хвилин — теж один пост, а не п'ять (27.11 00:07–00:13: ППО Київщина, ППО Чернігівщина,
// відбій Харківщина, ППО Сумщина, відбій Полтавщина/Черкащина — окремими постами).
long? ballPostId = null; string? ballPostFrom = null; var ballPostObl = new List<string>();
string? ballLaunchLine = null; // «🚀 Є пуск: …» — замість «Пуску ще немає» у пості загрози
var ballLaunchSeen = new HashSet<string>(); DateTime ballLaunchAt = DateTime.MinValue;
long? ballEndId = null; DateTime ballEndAt = DateTime.MinValue; var ballEndPpo = new List<string>(); var ballEndClear = new List<string>();
DateTime? lastBallistic = null; // ☄ коли востаннє будили через балістику (хаб джерел)
var kyivOff = new SortedSet<int>(); // 🔌 черги Києва, які ЗАРАЗ без світла (з постів єСвітло)
string? kyivOffAt = null;           // час останнього перемикання черг («11:30»)
long? mapPostId = null;             // 🗺 «жива» карта в каналі (перемальовуємо її, а не постимо нову)
var mapPostAt = DateTime.MinValue;  // коли в канал востаннє йшла карта (окремо чи з тривогою)

// Фоновий цикл: щохвилини оновлює офіційні тривоги в state (API) і постить новини в канал.
_ = RunAlertsLoop(channelPoster);
_ = RunNightLoop(channelPoster); // 🌙 ранковий підсумок ночі + на запит (night.request)
_ = RunOutlookLoop(channelPoster); // 🌙 увечері — «чого чекати цієї ночі» (канал + бот + застосунок)
// Живі новини каналу: короткі тексти цілей + карта окремо (раз на 10 хв) + денне зведення.
if (channelPoster is not null)
{
    _ = RunThreatNews(channelPoster);
    _ = RunMapLoop(channelPoster);
    _ = RunDailyDigest(channelPoster);
}
// Міські канали: зведення раз на 8 хв по своїй зоні (карта + «Шахед на Люботин»);
// тривога/відбій — у RunAlertsLoop.
foreach (var cc in cityChannels)
    _ = RunCityDigest(cc);
// 🚀 Крилаті ракети / бандеролі — окремий пост одразу (28.11: бандеролі на Харківщині о 11:08 не
// потрапили ні в основний канал — «жива дошка» лише тихо правилась, а з 11:12 показувала тільки Харків, —
// ні в харківський: зведення там раз на 8 хв, а ракета за цей час уже вилетіла з області).
if (channelPoster is not null) _ = RunMissileWatch(channelPoster, null);
foreach (var cc in cityChannels) if (cc.Poster is { } ccp) _ = RunMissileWatch(ccp, cc);

// 🚀 Ракети: нова крилата ракета / бандероль (не РСЗВ) у зоні каналу → пост зі звуком за ≤5 с.
// Нові місця тієї ж області за 10 хв — у той самий пост правкою; нова область після 3 хв — новий пост.
async Task RunMissileWatch(ChannelPoster poster, CityChannel? cc)
{
    long? postId = null; var postAt = DateTime.MinValue;
    var shown = new Dictionary<string, Threat>(); // Id → ціль у поточному пості
    while (true)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        try
        {
            var now = DateTime.Now;
            var all = tracker.Active.Where(t => t.Pos is not null).ToList();
            // Місцеві монітори міста (не хаб) у міському каналі й так постять одразу — там лише цілі хаба.
            var ms = all.Where(t => ThreatTracker.MissileAlertable(t, now) && (cc is null || t.Zone == "UA" && cc.InScope(t))).ToList();
            // Ключ — ціль + область: та сама ракета, що перелетіла в іншу область, — теж новина
            // (для міського каналу — щойно залетіла в його зону).
            static string Key(Threat t) => t.Id + "|" + OblastGeo.Region(t.Pos!.Value.lat, t.Pos!.Value.lon);
            var fresh = ms.Where(t => !shown.ContainsKey(Key(t))).ToList();
            if (fresh.Count == 0) continue;
            // Правкою (без звуку): нові місця в уже названих областях — 10 хв, нова область — лише перші 3 хв.
            // Нова область пізніше — новий пост зі звуком (люди там мають дізнатися).
            var postedObl = shown.Keys.Select(k => k[(k.IndexOf('|') + 1)..]).ToHashSet();
            bool newObl = fresh.Any(t => !postedObl.Contains(OblastGeo.Region(t.Pos!.Value.lat, t.Pos!.Value.lon)));
            bool edit = postId is not null && (now - postAt < TimeSpan.FromMinutes(3) || !newObl && now - postAt < TimeSpan.FromMinutes(10));
            if (!edit) shown.Clear();
            foreach (var t in ms) shown[Key(t)] = t;
            var list = shown.Values.DistinctBy(t => t.Id).ToList();
            var text = cc is null ? MissilePostMain(list, now) : MissilePostCity(cc, list, all, now);
            Ui.Line(ConsoleColor.Red, $"🚀 [{now:HH:mm:ss}] {(cc is null ? "основний" : cc.Name)} · ракети: {string.Join(", ", fresh.Select(t => t.LastPlace))}");
            if (edit && await poster.Edit(postId!.Value, text)) continue;
            postId = await poster.Post(text, null, silent: false);
            postAt = now;
        }
        catch (Exception ex) { Console.Error.WriteLine($"⚠ missiles{(cc is null ? "" : " " + cc.Name)}: " + ex.Message); }
    }
}

static string MissilePostMain(List<Threat> ms, DateTime now)
{
    var sb = new StringBuilder("🚀 <b>Ракетна небезпека</b>\n");
    foreach (var g in ms.GroupBy(t => OblastGeo.Region(t.Pos!.Value.lat, t.Pos!.Value.lon)))
    {
        sb.Append("📍 ").Append(H(g.Key)).Append(": ");
        sb.AppendLine(string.Join("; ", g.GroupBy(t => ThreatTracker.Label(t)).Select(k =>
            $"{H(k.Key)}{(k.Sum(t => Math.Max(1, t.Amount)) > 1 ? $" ×{k.Sum(t => Math.Max(1, t.Amount))}" : "")} → {H(string.Join(", ", k.Select(t => t.LastPlace).Distinct()))}")));
    }
    sb.AppendLine("➤ Будь ближче до укриття.");
    sb.AppendLine($"<i>🕒 {now:HH:mm}</i>");
    sb.AppendLine();
    sb.Append(ChannelFoot());
    return sb.ToString();
}

static string MissilePostCity(CityChannel cc, List<Threat> ms, List<Threat> all, DateTime now)
{
    var head = cc.Ru ? "🚀 <b>Ракетная опасность</b>\n" : "🚀 <b>Ракетна небезпека</b>\n";
    return cc.DigestText(head + cc.DigestCore(ms, all), null, null, now);
}

// 🏙 Зведення міського каналу: кожні 30 с дивимось цілі в зоні, пост — раз на 8 хв,
// коли картина змінилась (CityChannel.DigestStep). Карта зони — JPEG (~3× менше за PNG).
async Task RunCityDigest(CityChannel cc)
{
    string lastText = "";
    while (true)
    {
        await Task.Delay(TimeSpan.FromSeconds(30));
        try
        {
            var all = tracker.Active.Where(t => t.Pos is not null).ToList();
            var core = cc.DigestCore(all.Where(cc.InScope).ToList(), all);
            var now = DateTime.Now;
            switch (cc.DigestStep(core, now))
            {
                case CityChannel.DigestAction.Post:
                    var snap = await OfficialAlerts.FetchFull();
                    var text = cc.DigestText(core, snap.Ok ? snap.ByOblastWhole : null, snap.Ok ? snap.ByPolygon : null, now);
                    var id = await cc.Post(text, await BuildCityMap(cc), silent: !cc.DigestLoud);
                    cc.DigestSent(core, id, now);
                    lastText = text;
                    break;
                case CityChannel.DigestAction.Close:
                    if (cc.DigestId is { } did && cc.Poster is not null) await cc.Poster.Edit(did, cc.ClosedText(lastText, now), photo: true);
                    cc.DigestId = null;
                    break;
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"⚠ citydigest {cc.Name}: " + ex.Message); }
    }
}

// ── 🌙 Підсумок ночі: зібрати з історії каналів → карта + текст + state ────────
async Task<(byte[] png, string html, string plain, NightSummary.Data d)> BuildNight(DateTime from, DateTime to, bool publishState = true)
{
    await nightGate.WaitAsync();
    try { return await BuildNightCore(from, to, publishState); }
    finally { nightGate.Release(); }
}

async Task<(byte[] png, string html, string plain, NightSummary.Data d)> BuildNightCore(DateTime from, DateTime to, bool publishState)
{
    // Канали беремо зі списку діалогів (один запит) — а не ResolveUsername на кожен:
    // його Telegram жорстко лімітує (FLOOD_WAIT), і пуски/«у повітрі» тихо зникали.
    var mine = new List<Channel>();
    try { mine = (await client.Messages_GetAllDialogs()).chats.Values.OfType<Channel>().ToList(); }
    catch (Exception ex) { Console.Error.WriteLine("⚠ night dialogs: " + ex.Message); }
    List<Channel> ByNames(IEnumerable<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        return mine.Where(c => ChannelNames(c).Any(set.Contains)).ToList();
    }
    var radars = ByNames(uaChannels);
    radars.AddRange(mine.Where(c => privateUaIds.Contains(c.ID)));
    var kyiv = WatchKyiv ? ByNames(kyChannels) : new List<Channel>();
    var launch = ByNames(launchChannels);
    launch.AddRange(mine.Where(c => IsLaunchTitle(c.title) && !launch.Contains(c)));
    // Не підписаний (немає в діалогах) — пробуємо разово через ResolveUsername.
    foreach (var n in launchChannels.Where(n => !launch.Any(c => ChannelNames(c).Contains(n, StringComparer.OrdinalIgnoreCase))))
        try { if ((await client.Contacts_ResolveUsername(n)).chats.Values.OfType<Channel>().FirstOrDefault() is { } c) launch.Add(c); }
        catch (Exception ex) { Console.Error.WriteLine($"⚠ night: @{n} — {ex.Message}"); }
    if (launch.Count == 0) Console.Error.WriteLine("⚠ night: канал пусків не знайдено в діалогах — підпишись на @" + string.Join(", @", launchChannels));
    lock (NightSummary.BallLog) NightSummary.BallLog.Clear();
    // Офіційні звіти ПС ЗСУ (райони пуску ракет, напрямки БпЛА). official_channels=kpszsu
    var offNames = cfg.GetValueOrDefault("official_channels", "kpszsu")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => s.TrimStart('@')).ToList();
    var official = ByNames(offNames);
    foreach (var n in offNames.Where(n => !official.Any(c => ChannelNames(c).Contains(n, StringComparer.OrdinalIgnoreCase))))
        try { if ((await client.Contacts_ResolveUsername(n)).chats.Values.OfType<Channel>().FirstOrDefault() is { } c) official.Add(c); }
        catch (Exception ex) { Console.Error.WriteLine($"⚠ night: @{n} — {ex.Message}"); }
    nightOfficialChs = official;
    var d = await NightSummary.Collect(client, radars, kyiv, launch, official, from, to);
    try { lock (NightSummary.BallLog) File.WriteAllLines("night_ball.log", NightSummary.BallLog); } catch { }
    // Діагностика: які канали знайшлись і що з них зібрано (night.log поруч із night.png).
    try
    {
        string Names(List<Channel> l) => l.Count == 0 ? "—" : string.Join(", ", l.Select(c => c.username is { Length: > 0 } u ? "@" + u : $"«{c.title}»#{c.ID}"));
        File.WriteAllText("night.log",
            $"{DateTime.Now:dd.MM HH:mm:ss} вікно {from:dd.MM HH:mm}→{to:dd.MM HH:mm}\n"
            + $"діалогів-каналів: {mine.Count}\nрадари: {Names(radars)}\nКиїв: {Names(kyiv)}\nпуски: {Names(launch)}\n"
            + $"точок {d.Points.Count} · вибухів {d.Impacts.Count} · хвиль {d.Waves.Count} · maxAir {d.MaxAir} · балістика {d.Ballistics.Count}\n"
            + "звіт ПС ЗСУ: " + (d.Official is { } o
                ? $"ракет {o.Missiles} з [{string.Join(", ", o.MissileSites)}], БпЛА {o.Drones}/{o.Reactive} з [{string.Join(", ", o.DroneSites)}], збито {o.Down}, влучання {o.Hits}"
                : "не знайдено") + $" · канали: {Names(official)}\n");
    }
    catch { }
    if (publishState)
    {
        MapWriter.NightJson = NightSummary.StateJson(d);
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // підсумок одразу в застосунок
    }
    return (MapImage.RenderNight(d), NightSummary.Caption(d, html: true), NightSummary.Caption(d, html: false), d);
}

// Зберігає ніч в архів (data/nights/index.json + PNG) і пушить в Firebase.
void SaveNightArchive(NightSummary.Data d, byte[] png, bool isCustom)
{
    string repoRoot = Directory.Exists("src/Reader") ? Path.GetFullPath(".")
                    : Directory.Exists("../Reader") ? Path.GetFullPath("../..")
                    : Path.GetFullPath(".");
    var dirs = new HashSet<string>
    {
        Path.Combine(repoRoot, "src/Reader/data/nights"),
        Path.Combine(repoRoot, "app/data/nights"),
        Path.Combine(repoRoot, "release/WarAlarm-Windows/data/nights"),
        Path.Combine(repoRoot, "app/WarAlarm-Windows/data/nights")
    };
    string imgName = isCustom ? $"custom_{d.From:yyyyMMdd_HHmm}_{d.To:yyyyMMdd_HHmm}.png" : $"night_{d.From:yyyy-MM-dd}.png";
    var itemJson = NightSummary.ArchiveJson(d, imgName);

    foreach (var dir in dirs)
    {
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, imgName), png);
            if (isCustom)
            {
                File.WriteAllText(Path.Combine(dir, "custom.json"), itemJson);
            }
            else
            {
                var indexPath = Path.Combine(dir, "index.json");
                var items = new List<string>();
                var id = $"{d.From:yyyy-MM-dd}_{d.To:yyyy-MM-dd}";
                if (File.Exists(indexPath))
                {
                    try
                    {
                        var raw = File.ReadAllText(indexPath).Trim();
                        if (raw.StartsWith("[") && raw.EndsWith("]"))
                        {
                            var doc = JsonDocument.Parse(raw);
                            foreach (var elem in doc.RootElement.EnumerateArray())
                            {
                                if (elem.TryGetProperty("id", out var eid) && eid.GetString() == id) continue;
                                items.Add(elem.GetRawText());
                            }
                        }
                    }
                    catch { }
                }
                items.Insert(0, itemJson);
                File.WriteAllText(indexPath, "[\n  " + string.Join(",\n  ", items) + "\n]");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"⚠ SaveNightArchive ({dir}): {ex.Message}");
        }
    }

    if (MapWriter.Publisher is { } pub)
    {
        _ = Task.Run(async () =>
        {
            var id = isCustom ? $"custom_{d.From:yyyyMMdd_HHmm}" : $"{d.From:yyyy-MM-dd}_{d.To:yyyy-MM-dd}";
            await pub.Publish($"nights/{id}", itemJson);
        });
    }
    // Ранкова ніч — і в «Підсумки» застосунку (карта як у бота відкривається одразу).
    if (!isCustom && nightMaps is { } nm)
        _ = Task.Run(async () =>
        {
            try { await nm.Publish(NightMaps.Id(d.From, d.To), NightMaps.Min(d.From), NightMaps.Min(d.To), png, NightSummary.Caption(d, html: false)); }
            catch (Exception ex) { Console.Error.WriteLine("⚠ nightMaps · ранкова ніч: " + ex.Message); }
        });
}

async Task BatchGenerateNights(DateTime fromDate, DateTime toDate)
{
    var curr = fromDate.Date;
    while (curr < toDate.Date || (curr == toDate.Date && DateTime.Now.Hour >= 8))
    {
        var start = curr.AddHours(18);
        var end = curr.AddDays(1).AddHours(8);
        Ui.Line(ConsoleColor.Cyan, $"🌙 Збираю ніч {curr:dd.MM} → {curr.AddDays(1):dd.MM} ({start:dd.MM HH:mm}→{end:dd.MM HH:mm})…");
        try
        {
            var (png, html, plain, d) = await BuildNight(start, end);
            SaveNightArchive(d, png, isCustom: false);
            Ui.Line(ConsoleColor.Green, $"  ✅ Готово: точок {d.Points.Count}, вибухів {d.Impacts.Count}, пусків ~{d.Launched}, балістика {d.Ballistics.Sum(b => b.N)}");
        }
        catch (Exception ex)
        {
            Ui.Line(ConsoleColor.Red, $"  ❌ Помилка за {curr:dd.MM}: {ex.Message}");
        }
        curr = curr.AddDays(1);
    }
    Ui.Line(ConsoleColor.Green, "🎉 Пакетна генерація ночей завершена!");
}


// «🛵 вже пущено ~N (Курськ, Орел)» — хвилі з 17:00 цього вечора.
string? LaunchedTonight(DateTime now)
{
    var from = EveningOutlook.EveningOf(now).AddHours(17);
    List<LaunchBatch> bs; lock (launchLog) bs = launchLog.Where(x => x.at >= from).Select(x => x.b).ToList();
    if (bs.Count == 0) return null;
    var origins = bs.SelectMany(b => b.Items).GroupBy(i => i.Origin).OrderByDescending(g => g.Sum(i => i.N)).Take(4).Select(g => g.Key);
    return $"уже пущено ~{bs.Sum(b => b.Total)} ({string.Join(", ", origins)})";
}

// 🌙 «Чого чекати цієї ночі»: о 21:15 (або щойно прийде оцінка, якщо пізніше) — пост у канал,
// одне повідомлення в бот/пуш і картка в застосунку. Нова оцінка до 03:00 — правка того ж
// поста (без повторного пушу). Що вже опубліковано — у outlook_posted.txt (переживає перезапуск).
async Task RunOutlookLoop(ChannelPoster? channel)
{
    DateTime postedFor = DateTime.MinValue, postedUpd = DateTime.MinValue; long? postId = null;
    try
    {
        var p = File.ReadAllText("outlook_posted.txt").Split('|');
        postedFor = DateTime.ParseExact(p[0], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        postId = long.TryParse(p[1], out var pid) ? pid : null;
        postedUpd = DateTime.MinValue; // після перезапуску — звіримо з поточними даними
    }
    catch { }
    while (true)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15)); } catch { }
        try
        {
            var now = DateTime.Now;
            bool request = File.Exists("outlook.request");
            if (request) { try { File.Delete("outlook.request"); } catch { } postedFor = DateTime.MinValue; }
            var ev = EveningOutlook.EveningOf(now);
            if (!EveningOutlook.Has(ev)) continue;
            bool window = now.Hour >= 21 || now.Hour < 3;
            if (!request && (!window || now.Hour == 21 && now.Minute < 15)) continue;
            var upd = EveningOutlook.Updated;
            if (!request && now - upd < TimeSpan.FromMinutes(2)) continue; // кілька постів поспіль — чекаємо, поки допишуть
            var launched = LaunchedTonight(now);
            var lines = EveningOutlook.Lines(launched);
            if (lines.Count == 0) continue;
            MapWriter.OutlookJson = EveningOutlook.Json(launched);
            var title = EveningOutlook.Title(ev);
            var html = $"<b>{H(title)}</b>\n\n{H(string.Join("\n", lines))}\n\n<i>За оцінками моніторів — прогноз, а не факт. Стежте за тривогою.</i>\n{ChannelFoot()}";
            if (postedFor != ev)
            {
                postId = channel is null ? null : await channel.Post(html, null, silent: false);
                postedFor = ev; postedUpd = upd;
                try { File.WriteAllText("outlook_posted.txt", $"{ev:yyyy-MM-dd}|{postId}"); } catch { }
                MapWriter.Write(MapPath, tracker, MyDistrict, now);
                Ui.Line(ConsoleColor.Magenta, "🌙 «Чого чекати цієї ночі» опубліковано");
                await Alert(new AlarmInfo(now.ToString("HH:mm:ss"), "WarAlarm", title, string.Join("\n", lines), ThreatKind.Unknown, Urgent: false, Info: true));
            }
            else if (upd > postedUpd)
            {
                postedUpd = upd;
                if (channel is not null && postId is { } id) await channel.Edit(id, html);
                MapWriter.Write(MapPath, tracker, MyDistrict, now);
                Ui.Line(ConsoleColor.Magenta, "🌙 «Чого чекати цієї ночі» оновлено");
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ outlook: " + ex.Message); }
    }
}

// Ранковий підсумок о 08:30 (у канал + пуш) і генерація на запит файлом night.request
// (вміст «post» — ще й опублікувати в канал). Результат: night.png + night.txt.
async Task RunNightLoop(ChannelPoster? channel)
{
    var lastMorning = DateTime.Now.Hour >= 9 ? DateTime.Now.Date : DateTime.MinValue; // запуск пізніше — чекаємо завтра
    // Ранковий звіт ПС ЗСУ часто виходить ПІЗНІШЕ за підсумок (сьогодні о 09:01 його ще не було):
    // до 13:00 раз на 15 хв перепитуємо лише канал звітів і, коли з'явився, правимо пост.
    (NightSummary.Data d, long? postId, DateTime lastTry)? waitOfficial = null;
    while (true)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(10)); } catch { }
        if (waitOfficial is { } wo && (DateTime.Now.Date != wo.d.To.Date || DateTime.Now.Hour >= 13)) waitOfficial = null;
        if (waitOfficial is { } w && DateTime.Now - w.lastTry >= TimeSpan.FromMinutes(15))
        {
            waitOfficial = w with { lastTry = DateTime.Now };
            try
            {
                if (await NightSummary.FindOfficial(client, nightOfficialChs, w.d.To) is { } rep)
                {
                    waitOfficial = null;
                    var d2 = NightSummary.WithOfficial(w.d, rep);
                    var png2 = MapImage.RenderNight(d2);
                    File.WriteAllBytes("night.png", png2);
                    File.WriteAllText("night.txt", NightSummary.Caption(d2, html: false));
                    SaveNightArchive(d2, png2, isCustom: false);
                    MapWriter.NightJson = NightSummary.StateJson(d2);
                    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
                    if (channel is not null && w.postId is { } pid) await channel.EditPhoto(pid, png2, NightSummary.Caption(d2, html: true));
                    Ui.Line(ConsoleColor.Magenta, $"🌙 Підсумок ночі доповнено звітом ПС ЗСУ: ракет {rep.Missiles}, БпЛА {rep.Drones}");
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("⚠ night official: " + ex.Message); }
        }
        try
        {
            if (File.Exists("night_custom.request"))
            {
                try
                {
                    var req = File.ReadAllText("night_custom.request").Trim();
                    File.Delete("night_custom.request");
                    var sp = req.Split('|');
                    if (sp.Length >= 2 && DateTime.TryParse(sp[0], out var cf) && DateTime.TryParse(sp[1], out var ct))
                    {
                        Ui.Line(ConsoleColor.Magenta, $"🌙 Запит власного періоду: {cf:dd.MM HH:mm} → {ct:dd.MM HH:mm}…");
                        var (cpng, chtml, cplain, cd) = await BuildNight(cf, ct);
                        SaveNightArchive(cd, cpng, isCustom: true);
                        File.WriteAllText("night_custom.done", $"{cf:yyyy-MM-dd HH:mm}|{ct:yyyy-MM-dd HH:mm}");
                        Ui.Line(ConsoleColor.Magenta, "🌙 Власний період готовий!");
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine("⚠ custom night: " + ex.Message); }
            }

            var now = DateTime.Now;
            bool morning = now.Hour == 8 && now.Minute >= 30 && lastMorning != now.Date;
            bool request = File.Exists("night.request");
            if (!morning && !request) continue;
            bool post = morning;
            if (request)
            {
                try { post |= File.ReadAllText("night.request").Contains("post", StringComparison.OrdinalIgnoreCase); } catch { }
                try { File.Delete("night.request"); } catch { }
            }
            if (morning) lastMorning = now.Date;
            var (from, to) = NightSummary.Window(now); // 18:00 → 08:00
            Ui.Line(ConsoleColor.Magenta, $"🌙 Збираю підсумок ночі {from:dd.MM HH:mm} → {to:dd.MM HH:mm}…");
            var (png, html, plain, d) = await BuildNight(from, to);
            File.WriteAllBytes("night.png", png);
            File.WriteAllText("night.txt", plain);
            SaveNightArchive(d, png, isCustom: false);
            Ui.Line(ConsoleColor.Magenta, "🌙 Готово: night.png · цілей-точок " + d.Points.Count + " · вибухів " + d.Impacts.Count + " · пусків ~" + d.Launched);
            long? nightPost = null;
            if (post)
            {
                if (channel is not null) nightPost = await channel.Post(html, png, silent: true);
                await Alert(new AlarmInfo(now.ToString("HH:mm:ss"), "WarAlarm", "🌙 Підсумок ночі", plain, ThreatKind.Unknown, Urgent: false, Info: true));
            }
            if (d.Official is null && now.Hour < 13) waitOfficial = (d, nightPost, now);
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ night: " + ex.Message); }
    }
}

// Карта в канал раз на 10 хв — але лише коли є що показати (цілі або тривоги).
// Проти спаму: одна «жива» карта, яку ми ПЕРЕМАЛЬОВУЄМО (editMessageMedia) до години;
// новий пост (без звуку) — лише раз на годину і лише коли щось летить. Коли в повітрі
// нікого і тривоги ті самі (Крим/Луганщина горять завжди) — карту не чіпаємо.
async Task RunMapLoop(ChannelPoster channel)
{
    string lastKey = "";
    while (true)
    {
        await Task.Delay(TimeSpan.FromMinutes(10));
        try
        {
            var snap = await OfficialAlerts.FetchFull();
            int liveN = AirborneNow(tracker.Active.Where(t => t.Pos is not null).Sum(t => t.Amount)); // бортів у повітрі (карта або оцінка моніторів)
            if (liveN == 0 && snap.RedUa.Count == 0 && snap.YellowUa.Count == 0) continue;
            var key = string.Join(",", snap.RedUa.OrderBy(x => x)) + "|" + string.Join(",", snap.YellowUa.OrderBy(x => x));
            if (liveN == 0 && key == lastKey) continue;          // нічого нового
            lastKey = key;
            var png = await BuildBotMapPng(channel: true);
            if (png is null) continue;
            var caption = MapCaption(snap, liveN);
            if (mapPostId is { } mid && DateTime.Now - mapPostAt < TimeSpan.FromHours(1)
                && await channel.EditPhoto(mid, png, caption)) continue;   // оновили ту саму карту
            if (liveN == 0 || DateTime.Now - mapPostAt < TimeSpan.FromMinutes(30)) continue; // тиша / карта була з тривогою
            mapPostId = await channel.Post(caption, png, silent: true);
            mapPostAt = DateTime.Now;
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ maploop: " + ex.Message); }
    }
}

// Фоновий цикл офіційних тривог: оновлює API (state.alerts) + новини в канал при змінах.
async Task RunAlertsLoop(ChannelPoster? channel)
{
    var prevRed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var prevActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // області з тривогою (полігони)
    bool seeded = false, activeSeeded = false;
    // Каскад тривог/відбоїв (області вмикаються одна за одною 1–3 хв) — не серія постів,
    // а ОДИН пост, який доповнюємо редагуванням. Нове велике місто — завжди новий пост (зі звуком).
    (long id, List<string> regions, DateTime at, bool photo)? alarmPost = null, clearPost = null;
    var cascade = TimeSpan.FromMinutes(3);
    // Відбій — лише коли області немає у ДВОХ опитуваннях поспіль (~40 с): один дивний
    // знімок не дає хибного «ВІДБІЙ по всій країні» з подальшою «тривогою» назад.
    var missOnce = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var alarmOnSince = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    var alarmOffAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    bool alarmSeeded = false;
    bool warnedFail = false;
    while (true)
    {
        try
        {
            var snap = await OfficialAlerts.FetchFull();
            // Збій API — це не відбій: нічого не міняємо (ні пости, ні цілі на карті).
            if (!snap.Ok)
            {
                if (!warnedFail) Console.Error.WriteLine("⚠ alerts: API тривог не відповів — тримаю попередній стан");
                warnedFail = true;
                await Task.Delay(TimeSpan.FromSeconds(20));
                continue;
            }
            warnedFail = false;

            // 🏙 Міські канали: тривога/відбій по точці центру міста (власний стан, свій try).
            foreach (var cc in cityChannels)
                try
                {
                    if (cc.AlertStep(snap.LevelAt(cc.Center.lat, cc.Center.lon), DateTime.Now) is { } post)
                        await cc.Post(post, await BuildCityMap(cc));
                }
                catch (Exception ex) { Console.Error.WriteLine($"⚠ alerts {cc.Name}: " + ex.Message); }

            // ── Офіційний відбій прибирає цілі (щоб шахеди не висіли після відбою) ──
            // ByPolygon = області з червоною/жовтою тривогою. Коли область виходить із
            // цього набору — офіційно відбій, прибираємо цілі, що фізично в ній.
            var nowActive = new HashSet<string>(snap.ByPolygon.Keys, StringComparer.OrdinalIgnoreCase);
            if (activeSeeded)
            {
                // Тільки «затихлі» цілі (без оновлень >2 хв): жива ціль, яку радар ще
                // веде, лишається — інакше на початку нальоту (тривогу ще не оголосили)
                // ми б стирали свіже раннє попередження.
                bool Quiet(Threat t) => (DateTime.Now - t.LastUpdate) > TimeSpan.FromMinutes(2);
                int removed = 0;
                if (nowActive.Count == 0)
                    removed = tracker.SweepWhere(t => t.Pos is not null && Quiet(t)).Count; // ніде тривоги → знімаємо затихлі
                else
                {
                    foreach (var obl in prevActive.Where(o => !nowActive.Contains(o)))
                        removed += tracker.SweepWhere(t => t.Pos is { } p && Quiet(t) && OblastGeo.PolyName(p.lat, p.lon) == obl).Count;
                    // І постійно — по РАЙОНАХ (AlarmZones): ціль, що довше 2 хв стоїть у районі без
                    // тривоги, знімаємо. По областях було мало: прифронтовий район Харківщини чи
                    // Дніпропетровщини під тривогою завжди, і шахеди годинами висіли в зоні відбою.
                    var zoneSnap = snap;
                    removed += AlarmZones.Sweep(tracker, DateTime.Now, (la, lo) => zoneSnap.LevelAt(la, lo) is not null).Count;
                }
                if (removed > 0)
                {
                    Ui.Line(ConsoleColor.Green, $"✅ Офіційний відбій — прибрано цілей: {removed}");
                    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
                }
            }
            prevActive = nowActive;
            ActiveAlarmOblasts.Clear(); ActiveAlarmOblasts.UnionWith(nowActive);
            // 🚀 Прогноз груп пуску зупиняється на межі відбою (як справжні цілі в застосунку).
            if (snap.Ok) { var alarmSnap = snap; LaunchGroups.InAlarm = (la, lo) => alarmSnap.LevelAt(la, lo) is not null; }
            AreaLog.Sync(snap, DateTime.Now); // 📈 історія тривог по районах: звірка з офіційним фідом
            MapWriter.AlertsSinceJson = AlarmSince.Update(snap, DateTime.Now); // ⏱ відтінки «щойно / давно»
            activeSeeded = true;
            // 1) API: покласти тривоги у state → публікується у Firebase (state/alerts).
            MapWriter.AlertsJson = BuildAlertsJson(snap);
            // Розділення тривог по районах + області, що горять цілком (для карти map.html).
            MapWriter.RaionsJson = snap.ByRaion is { Count: > 0 }
                ? System.Text.Json.JsonSerializer.Serialize(snap.ByRaion) : "";
            MapWriter.OblastWholeJson = snap.ByOblastWhole is { Count: > 0 }
                ? System.Text.Json.JsonSerializer.Serialize(snap.ByOblastWhole) : "";
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
            // 2) Канал: новини при змінах.
            // Пости — на червону тривогу на ВСЮ область (районні тривоги на фронті мигають щохвилини).
            // 📊 Для зведення: тривога в області — хоч у частині районів (28.11 зведення писало «Тривог по
            // областях: 0» після ночі з тривогами — рахувались лише тривоги на ВСЮ область). Повтор тієї ж
            // області ≤10 хв після відбою — та сама тривога (прифронтові райони мигають).
            {
                var anyUa = snap.RedUa.Concat(snap.YellowUa).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var tnow = DateTime.Now;
                foreach (var o in anyUa.Where(o => !alarmOnSince.ContainsKey(o)))
                {
                    bool flicker = alarmOffAt.TryGetValue(o, out var off) && tnow - off < TimeSpan.FromMinutes(10);
                    bool already = !alarmSeeded && dayRed.ContainsKey(o); // перезапуск: уже пораховано до нього
                    if (!flicker && !already) lock (dayRed) dayRed[o] = dayRed.GetValueOrDefault(o) + 1;
                    alarmOnSince[o] = tnow;
                }
                foreach (var o in alarmOnSince.Keys.Where(o => !anyUa.Contains(o)).ToList()) { alarmOnSince.Remove(o); alarmOffAt[o] = tnow; }
                alarmSeeded = true;
            }
            var nowRed = new HashSet<string>(snap.RedWholeUa ?? snap.RedUa, StringComparer.OrdinalIgnoreCase);
            if (seeded)
            {   // зникла вперше — ще вважаємо під тривогою; зникла вдруге поспіль — відбій
                var firstMiss = prevRed.Where(r => !nowRed.Contains(r) && !missOnce.Contains(r)).ToList();
                missOnce = new HashSet<string>(firstMiss, StringComparer.OrdinalIgnoreCase);
                nowRed.UnionWith(firstMiss);
            }
            if (!seeded) { prevRed = nowRed; seeded = true; }
            else if (channel is not null)
            {
                var newly = nowRed.Where(r => !prevRed.Contains(r)).ToList();
                var cleared = prevRed.Where(r => !nowRed.Contains(r)).ToList();
                // Тривога / відбій → перемальовуємо й постимо карту разом із текстом.
                if (newly.Count > 0)
                {
                    bool bigNew = newly.Any(r => BigLabel(r) != r);
                    if (alarmPost is { } ap && DateTime.Now - ap.at < cascade && !bigNew)
                    {   // каскад: дописуємо області в той самий пост
                        ap.regions.AddRange(newly.Where(r => !ap.regions.Contains(r)));
                        await channel.Edit(ap.id, BuildAlarmPost(ap.regions, snap), ap.photo);
                    }
                    else if (await BuildBotMapPng(channel: true) is var png
                             && await channel.Post(BuildAlarmPost(newly, snap), png) is { } id)
                    {
                        alarmPost = (id, newly.ToList(), DateTime.Now, png is not null);
                        mapPostId = null; mapPostAt = DateTime.Now; // свіжа карта вже в каналі
                    }
                    clearPost = null;
                }
                else if (cleared.Count > 0)
                {
                    if (clearPost is { } cp && DateTime.Now - cp.at < cascade && nowRed.Count > 0)
                    {
                        cp.regions.AddRange(cleared.Where(r => !cp.regions.Contains(r)));
                        await channel.Edit(cp.id, BuildClearPost(cp.regions, snap.RedUa.Count), cp.photo);
                    }
                    else if (await BuildBotMapPng(channel: true) is var png
                             && await channel.Post(BuildClearPost(cleared, snap.RedUa.Count), png) is { } id)
                    {
                        clearPost = (id, cleared.ToList(), DateTime.Now, png is not null);
                        mapPostId = null; mapPostAt = DateTime.Now;
                    }
                    alarmPost = null;
                }
                prevRed = nowRed;
            }
            else prevRed = nowRed;
        }
        catch (Exception ex) { Console.Error.WriteLine("⚠ alerts: " + ex.Message); }
        await Task.Delay(TimeSpan.FromSeconds(20));
    }
}

// Денне авто-зведення в канал — раз на добу, о ~09:00, потім лічильники скидаються.
async Task RunDailyDigest(ChannelPoster channel)
{
    var lastDay = DateTime.Now.Date;
    bool postedToday = DateTime.Now.Hour >= 9; // запуск після 9 → чекаємо завтра
    while (true)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(5)); } catch { }
        var now = DateTime.Now;
        if (now.Date != lastDay) { lastDay = now.Date; postedToday = false; }
        if (postedToday || now.Hour < 9) SaveDigestState();
        if (!postedToday && now.Hour >= 9)
        {
            postedToday = true;
            try { await channel.Post(BuildDigest(), null, silent: true); } catch (Exception ex) { Console.Error.WriteLine("⚠ digest: " + ex.Message); }
            lock (dayRed) dayRed.Clear();
            lock (daySeen) daySeen.Clear();
            SaveDigestState();
        }
    }
}

string BuildDigest()
{
    var sb = new StringBuilder();
    sb.AppendLine("📊 <b>Зведення за добу</b>");
    sb.AppendLine();
    int announces = dayRed.Values.Sum();
    sb.AppendLine($"🔴 Тривог по областях: {announces} (уся область або частина районів)");
    if (dayRed.Count > 0)
        sb.AppendLine("🔥 Найгарячіше: " + H(string.Join(", ",
            dayRed.OrderByDescending(k => k.Value).Take(3).Select(k => $"{ShortReg(k.Key)} ×{k.Value}"))));
    List<string> seenNow; lock (daySeen) seenNow = daySeen.ToList();
    // За підписом, а не за видом: Target і Unknown — обидва «цілі» (було «цілі 43 · цілі 32»).
    var byKind = seenNow.GroupBy(x => KindShortEnum(x.Split('|')[0])).ToDictionary(g => g.Key, g => g.Count());
    if (byKind.Count > 0)
        sb.AppendLine("🛸 Цілей помічено: " + H(string.Join(" · ",
            byKind.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))));
    if (announces == 0 && byKind.Count == 0) sb.AppendLine("😌 Доба була відносно спокійною.");
    sb.AppendLine();
    sb.Append("<i>🕊 Бережіть себе 🇺🇦 · автозведення WarAlarm</i>");
    return sb.ToString();
}

// HTML-екранування динамічного тексту для постів у канал (parse_mode=HTML).
static string H(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

// Цитата з чужого каналу без «хвоста»: підписи («✙ Розвідка неба ✙ ✙Підтримати канал✙»),
// посилання, @згадки — у нашому пості це шум.
static string CleanQuote(string s)
{
    var t = Regex.Replace(s, @"[✙✚].*$|(?i)підтримати\s+канал.*$|підписатис[ья].*$|https?://\S+|@\w+", " ");
    return Regex.Replace(t, @"\s{2,}", " ").Trim(' ', '|', '·', '-', '—');
}
// Згадка про роботу ППО в пості локального каналу («працює ППО», «робота ППО», зенітки).
static bool PpoMention(string s) => Regex.IsMatch(s.ToLowerInvariant(), @"\bппо\b|протиповітрян|зенітн");

// ☢️ Явна РАДІАЦІЙНА/ЯДЕРНА НЕБЕЗПЕКА — тільки офіційне формулювання сигналу, НЕ новини.
// Найвищий пріоритет → хибний спрацьовує неприпустимий, тож фільтр суворий:
//   • ловимо формальні сигнали: «радіаційна небезпека/тривога», «ядерний удар/вибух/тривога»;
//   • відкидаємо політичну балаканину: «погроза/ризик/заява/навчання/шантаж/риторика».
static bool NuclearMention(string s)
{
    var l = s.ToLowerInvariant();
    bool strong = Regex.IsMatch(l,
        @"радіаційн\w*\s+(небезпек|тривог|загроз)|оголош\w*\s+радіац|ядерн\w*\s+(удар|вибух|тривог)|радіоактивн\w*\s+(хмар|заражен|викид)");
    bool newsy = Regex.IsMatch(l,
        @"погроз|погрож|ризик|заяв|може застосув|навчанн|навчальн|шантаж|риторик|імовірн|ймовірн|аналіт|експерт|сценарі");
    return strong && !newsy;
}

// 🚀 Пуски ракет/КАБ/ШАХЕДІВ, зліт носіїв, ракетна небезпека — окреме попередження.
static bool LaunchMention(string s)
{
    var l = s.ToLowerInvariant();
    bool strong = Regex.IsMatch(l,
          @"ракетн\w*\s+небезпек"
        + @"|(пуск|запуск|запустил|старт|зл[іе]т|взл[её]т|вил[ье]т|вылет|піднял|поднял|зафіксован\w*\s+пуск)\w*[^.\n]{0,40}(ракет|каб|крилат|крылат|кинжал|кинджал|шахед|шахід|бпла|дрон|геран|мопед|балалайк|ударн|носі|рсзо|рсзв|м[іи]г|mig|ту-?\d|су-?\d)"
        + @"|(?:м[іи]г|mig)[-\s]?31[^.\n]{0,30}(зл[іе]т|взл[её]т|піднял|поднял|в\s+повітр|в\s+воздух|в\s+небі|в\s+небе)"
        + @"|заход\w*\s+на\s+пуск"
        + @"|(\d{1,3})\s*[^.\n]{0,15}(шахед|шахід|ударн\w*\s+бпла)[^.\n]{0,25}(запуст|пуск|курс на україн|на україн|стартув)");
    bool newsy = Regex.IsMatch(l, @"можлив|ймовірн|імовірн|ризик|погроз|навчанн|аналіт|сценарі|минул|вчора|за добу|за ніч.{0,10}(підсум|збит)|збили|збито|знищено"
        // «Приблизна візуалізація польоту… за власними підрахунками» (11.12 12:29) — підсумок атаки, а не пуск.
        + @"|візуаліз|визуализ|підрахун|подсчет|підсумк|итог");
    // «Станом на зараз тушки не активні, а масових пусків шахедів не було… Всім тихої ночі» (26.11 22:45
    // @nebo_raketa) — це «пусків НЕМА», а пішло «🚀 УВАГА — ПУСК ШАХЕДІВ» у канал і пушем із сиреною.
    bool none = Regex.IsMatch(l, @"не\s+було|не\s+бyло|немає|(?<!\p{L})нема(?!\p{L})|не\s+активн|не\s+фіксу|не\s+спостеріга|не\s+очіку"
        + @"|без\s+(?:масов\w*\s+)?пуск|загроз\w*\s+(?:немає|нема|відсутн)|тихої\s+ночі|добраніч|спокійної\s+ночі|не\s+было|нет\s+пуск"
        // 11.12: «Відбій ракетної небезпеки» (00:59), «пусків ракет ще не відмічалось» (08:14), «5 бортів Ту-160
        // після пуску повертаються на аеродром» (09:24), «при підльоті до кордону буде оголошено ракетну небезпеку»
        // (09:28) — усе пішло як «🚀 УВАГА — ПУСКИ РАКЕТ».
        + @"|не\s+відміч|не\s+зафіксов|не\s+отмеча|не\s+зафиксир|(?<!\p{L})відбій|(?<!\p{L})отбой|поверта\w*\s+на\s+(?:аеродром|базу)|возвраща\w*\s+на\s+(?:аэродром|базу)"
        + @"|буде\s+оголош|будет\s+объявл");
    return strong && !newsy && !none;
}

// Кількість із поста про пуск: «~30 шахедів», «30 ударних БпЛА», «пуск 30 …».
// Назви техніки — не кількість: «+ пуски з ще 2 Ту-160… очікуємо близько 36 крилатих ракет» (11.12 08:46) стало
// «ПУСК ~160 РАКЕТ», а «зліт до 5 бортів Ту-160» — «ПУСК ~5 РАКЕТ» (борт — літак, а не ракета).
static int? LaunchCount(string s)
{
    var l = Regex.Replace(Slang.StripCraft(s.ToLowerInvariant()),
        @"(?<!\p{L})\d{1,3}\s*(?:х\s*)?(?:бортів|бортов|борти|борта|борт|літак\w*|самол\w*|носі\w*|ту-?шк\w*|тушк\w*)", " ");
    var m = Regex.Match(l, @"(\d{1,3})\s*(?:[a-zа-яїієґ'ʼ\-]+\s+){0,2}(шахед|шахід|бпла|дрон|геран|ціл|од)");
    if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n is > 0 and <= 1000) return n;
    var m2 = Regex.Match(l, @"пуск\w*\s*~?\s*(\d{1,3})");
    if (m2.Success && int.TryParse(m2.Groups[1].Value, out var n2) && n2 is > 0 and <= 1000) return n2;
    var m3 = Regex.Match(l, @"(\d{1,3})\s*(?:[a-zа-яїієґ'ʼ\-]+\s+){0,1}ракет");
    if (m3.Success && int.TryParse(m3.Groups[1].Value, out var n3) && n3 is > 0 and <= 300) return n3;
    return null;
}
static string ShortReg(string ua) => ua.Replace(" область", "").Replace("м. ", "").Trim();
static string KindShortEnum(string k) => k switch
{
    "Drone" => "шахеди", "Missile" => "ракети", "Ballistic" => "балістика",
    "Kab" => "КАБи", "Aviation" => "авіація", "Fpv" => "ФПВ", _ => "цілі",
};

static string BuildAlertsJson(OfficialAlerts.Snapshot s)
{
    static string Q(string x) => "\"" + x.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    string Arr(IEnumerable<string> xs) => "[" + string.Join(",", xs.Select(Q)) + "]";
    var by = new StringBuilder("{");
    bool first = true;
    foreach (var kv in s.ByPolygon)
    {
        if (!first) by.Append(',');
        first = false;
        by.Append(Q(kv.Key)).Append(':').Append(Q(kv.Value));
    }
    by.Append('}');
    var ts = ((DateTimeOffset)DateTime.UtcNow).ToUnixTimeMilliseconds();
    return $"{{\"ts\":{ts},\"redCount\":{s.RedUa.Count},\"yellowCount\":{s.YellowUa.Count},"
         + $"\"red\":{Arr(s.RedUa)},\"yellow\":{Arr(s.YellowUa)},\"byOblast\":{by}}}";
}

static string BigLabel(string ua) =>
    ua.Contains("Київ") ? "КИЇВ" : ua.Contains("Харків") ? "ХАРКІВ" : ua.Contains("Дніпро") ? "ДНІПРО" : ua;

// Список областей коротко: «Київ, Харківська, Сумська» (+ «і ще N», щоб не було стіни тексту).
static string RegionList(IEnumerable<string> regions, int max = 10)
{
    var l = regions.Select(ShortReg).ToList();
    return H(string.Join(", ", l.Take(max))) + (l.Count > max ? $" і ще {l.Count - max}" : "");
}

// Червоні області для підпису: «Київська (райони)», коли тривога лише в частині районів.
static string RedList(OfficialAlerts.Snapshot s, int max = 12)
{
    var l = s.RedUa.Select(r => ShortReg(r) + (s.PartUa?.Contains(r) == true ? " (райони)" : "")).ToList();
    return H(string.Join(", ", l.Take(max))) + (l.Count > max ? $" і ще {l.Count - max}" : "");
}

static string BuildAlarmPost(List<string> newly, OfficialAlerts.Snapshot s)
{
    var sb = new StringBuilder();
    var big = newly.Where(r => BigLabel(r) != r).Select(BigLabel).Distinct().ToList();
    if (big.Count > 0)
        sb.AppendLine("🚨 <b>" + H(string.Join(" · ", big)) + " — ТРИВОГА!</b>");
    sb.AppendLine("🔴 <b>Повітряна тривога</b>");
    sb.AppendLine("📍 " + RegionList(newly));
    sb.AppendLine();
    sb.AppendLine($"🇺🇦 По країні: 🔴 {s.RedUa.Count} · 🟡 {s.YellowUa.Count} обл.");
    sb.AppendLine("➤ Прямуйте в укриття. Бережіть себе 🇺🇦");
    sb.AppendLine();
    sb.Append(ChannelFoot());
    return sb.ToString();
}

// Підпис до карти в канал: пояснює обстановку (а не гола картинка).
static string MapCaption(OfficialAlerts.Snapshot s, int targets)
{
    int red = s.RedUa.Count, yel = s.YellowUa.Count;
    var sb = new StringBuilder();
    sb.AppendLine($"🗺 <b>Карта тривог</b> · {DateTime.Now:HH:mm}");
    sb.AppendLine($"🔴 {red} · 🟡 {yel} обл. · 🛸 у повітрі ~{targets}");
    if (red > 0) sb.AppendLine("🔥 " + RedList(s));
    sb.AppendLine();
    sb.Append(ChannelFoot());
    return sb.ToString();
}

static string BuildClearPost(List<string> cleared, int remaining)
{
    var sb = new StringBuilder();
    if (remaining == 0)
    {
        sb.AppendLine("🟢 <b>ВІДБІЙ по всій країні</b> 🕊");
        sb.AppendLine("✅ " + RegionList(cleared));
        sb.AppendLine();
        sb.Append("<i>🤖 WarAlarm · бережіть себе 🇺🇦</i>");
        return sb.ToString();
    }
    sb.AppendLine("🟢 <b>Відбій</b>");
    sb.AppendLine("✅ " + RegionList(cleared));
    sb.AppendLine();
    sb.AppendLine($"🔴 Ще під тривогою: {remaining} обл.");
    sb.AppendLine();
    sb.Append(ChannelFoot());
    return sb.ToString();
}

// Живі новини: ОДНА «жива дошка» цілей, яку ми редагуємо, поки картина змінюється.
// Раніше кожна зміна була новим постом (26.10: ~110 постів/год, 40% — дослівні повтори).
// Новий пост (зі звуком) — лише коли сталося важливе: нове велике місто під нальотом,
// новий «💥 Гучно / ❗ На підльоті / ⚠️ Над… / 🛡 ППО», або дошка застаріла (30 хв) чи її
// засипало іншими постами. Решта — тихе редагування того самого поста.
Task RunThreatNews(ChannelPoster channel) => RunLiveBoard(channel, _ => true, (active, ppoNow) =>
    {
        lock (daySeen) foreach (var t in active) daySeen.Add($"{t.Kind}|{t.LastPlace}"); // для зведення
        // Налёт на велике місто (Київ/Харків/Дніпро) → короткий формат; інакше — по областях.
        var raidCities = active.Select(NearBigCity).Where(c => c != null).Select(c => c!).Distinct().ToList();
        var core = raidCities.Count > 0
            ? BuildCityRaidPost(active, raidCities, ppoNow)
            : BuildOblastPost(active, AirborneNow(active.Sum(t => t.Amount)));
        return (core, raidCities.ToHashSet());
    }, "Цілей у повітрі більше не видно", ChannelFoot(), LiveFoot, "");

// Спільна логіка «живої дошки» (основний канал і міські): [filter] — які цілі дошка бачить,
// [build] — текст (без підпису) + міста під нальотом, [closeText]/[closeFoot] — фінальний рядок,
// коли небо чисте 2 хв, [liveFoot] — рядок «🕒 оновлюється», [tag] — для логів.
async Task RunLiveBoard(ChannelPoster channel, Func<Threat, bool> filter,
    Func<List<Threat>, HashSet<string>, (string core, HashSet<string> cities)> build,
    string closeText, string closeFoot, Func<string> liveFoot, string tag)
{
    long? liveId = null;
    string liveCore = "";
    var liveAt = DateTime.MinValue;   // коли дошку запостили
    var lastChange = DateTime.MinValue;
    var lastActive = DateTime.MinValue;
    var liveCities = new HashSet<string>();
    var liveHot = new HashSet<string>();
    while (true)
    {
        // Швидко: реактивні цілі перетинають місто за ~30 с, тож перевіряємо
        // кожні 5 с. Перша поява → пост за ≤5 с; під час налёту оновлення ~20 с.
        await Task.Delay(TimeSpan.FromSeconds(5));
        try
        {
            var active = tracker.Active.Where(t => t.Pos is not null && filter(t)).ToList();
            if (active.Count == 0)
            {
                // Небо чисте ≥2 хв → закриваємо дошку підсумком «тихо» (редагуванням, без нового поста).
                if (liveId is { } done && DateTime.Now - lastActive > TimeSpan.FromMinutes(2))
                {
                    await channel.Edit(done, liveCore + $"✅ <b>{closeText}</b> · {DateTime.Now:HH:mm}\n\n" + closeFoot);
                    liveId = null; liveCore = ""; liveCities.Clear(); liveHot.Clear();
                }
                continue;
            }
            lastActive = DateTime.Now;
            // Міста, де щойно (≤3 хв) згадали роботу ППО — для банера «🛡 Працює ППО».
            var ppoNow = new HashSet<string>(
                ppoSeen.Where(kv => DateTime.Now - kv.Value < TimeSpan.FromMinutes(3)).Select(kv => kv.Key));
            var (core, cities) = build(active, ppoNow);
            if (core == liveCore) continue;                                     // нічого нового
            if (DateTime.Now - lastChange < TimeSpan.FromSeconds(20)) continue; // не частіше за 20 с
            lastChange = DateTime.Now;

            var hot = core.Split('\n').Where(l => l.StartsWith("💥") || l.StartsWith("❗") || l.StartsWith("⚠️") || l.StartsWith("🛡")).ToHashSet();
            // Важливе: нове місто під нальотом — одразу; новий «💥/❗/⚠️» — не частіше ніж раз
            // на хвилину (ціль «над районом» перебирає райони — це не привід дзенькати щоразу).
            bool important = !cities.IsSubsetOf(liveCities)
                || (!hot.IsSubsetOf(liveHot) && DateTime.Now - liveAt > TimeSpan.FromMinutes(1));
            bool buried = channel.LastId != liveId && DateTime.Now - liveAt > TimeSpan.FromMinutes(5);
            bool stale = DateTime.Now - liveAt > TimeSpan.FromMinutes(30);
            var text = core + liveFoot();

            if (liveId is not { } id || important || buried || stale || !await channel.Edit(id, text))
            {
                liveId = await channel.Post(text, null, silent: !important); // текст; карта — окремо (10 хв)
                liveAt = DateTime.Now;
            }
            liveCore = core; liveCities = cities; liveHot = hot;
        }
        catch (Exception ex) { Console.Error.WriteLine($"⚠ threatnews{(tag.Length > 0 ? " " + tag : "")}: " + ex.Message); }
    }
}

static string LiveFoot() => $"<i>🕒 {DateTime.Now:HH:mm} · оновлюється · 🤖 WarAlarm</i>";

static string KindShort(ThreatKind k) => k switch
{
    ThreatKind.Ballistic => "Балістика",
    ThreatKind.Missile => "Ракета",
    ThreatKind.Kab => "КАБ",
    ThreatKind.Aviation => "Авіація",
    ThreatKind.Drone => "БпЛА",
    ThreatKind.Fpv => "ФПВ",
    _ => "Ціль",
};

// Велике місто (Київ/Харків/Дніпро) у радіусі ~35 км → «режим налёту».
static string? NearBigCity(Threat t)
{
    if (t.Pos is not { } p) return null;
    // ВАЖЛИВО: обласна ціль («Київ (обл.)») прив'язана до центру області (≈ центр
    // міста) і хибно вмикала «КИЇВ — ЗАГРОЗА!». Режим налёту — лише для ТОЧНИХ цілей,
    // не для обласних згадок. Інакше канал кричить фейкову тривогу на місто.
    if (t.LastPlace.EndsWith("(обл.)")) return null;
    var big = new (string name, double lat, double lon)[]
    {
        ("Київ", 50.4501, 30.5234), ("Харків", 49.9935, 36.2304), ("Дніпро", 48.4647, 35.0462),
    };
    foreach (var c in big)
        if (ThreatGeo.Km(p, (c.lat, c.lon)) <= 35) return c.name;
    return null;
}

// Звичайний формат (вся Україна): згруповано по областях — «🛩 БпЛА → Луцьк».
// Без підпису: дошка сама додає рядок «🕒 оновлено» (RunThreatNews).
static string BuildOblastPost(List<Threat> active, int airborne = -1)
{
    var sb = new StringBuilder();
    var byRegion = active.Where(t => t.Pos is not null)
        .GroupBy(t => OblastGeo.RegionNear(t.Pos!.Value.lat, t.Pos!.Value.lon))
        .OrderByDescending(g => g.Sum(t => t.Amount))
        .ToList();
    int total = airborne >= 0 ? airborne : active.Where(t => t.Pos is not null).Sum(t => t.Amount);
    sb.Append("🛸 <b>У повітрі ~").Append(total).AppendLine("</b> · рух по областях");
    sb.AppendLine();
    // Усі області, поки пост вміщається в Telegram (4096; з запасом на підпис). Раніше — лише 10 і
    // «…і ще 4 обл.» без назв, хоч пост був на 800 символів (26.11).
    const int MaxLen = 3300;
    var rest = new List<string>();
    foreach (var g in byRegion)
    {
        var part = new StringBuilder();
        part.Append("📍 <b>").Append(H(g.Key)).AppendLine("</b>");
        // Одна ціль, яку один канал назвав «ціль», а інший «БпЛА», — один рядок (26.11: «🎯 Ціль → Путивль»
        // і одразу «🛩 БпЛА → Путивль»). «Ціль» лишається, лише коли в цьому місці нічого точнішого.
        var specific = new HashSet<string>(g.Where(t => t.Kind != ThreatKind.Target).Select(t => t.LastPlace.Length > 0 ? t.LastPlace : g.Key));
        var items = g.OrderByDescending(t => t.Amount)
            .Select(t => (t, place: t.LastPlace.Length > 0 ? t.LastPlace : g.Key))
            .Where(x => !(x.t.Kind == ThreatKind.Target && specific.Contains(x.place)))
            .GroupBy(x => (x.t.Kind, x.place)).Select(x => x.First()).ToList();
        foreach (var (t, place) in items.Take(6))
            part.Append(ThreatParser.Icon(t.Kind)).Append(' ').Append(KindShort(t.Kind))
                .Append(t.Amount > 1 ? $" ×{t.Amount}" : "").Append(" → ").AppendLine(H(place));
        if (items.Count > 6) part.AppendLine($"…і ще {items.Count - 6}");
        part.AppendLine();
        if (rest.Count == 0 && sb.Length + part.Length <= MaxLen) sb.Append(part);
        else rest.Add($"{g.Key} ({g.Sum(t => t.Amount)})");
    }
    // Не влізло — хоч назви областей і скільки там.
    if (rest.Count > 0) sb.Append("…і ще: ").AppendLine(H(string.Join(", ", rest))).AppendLine();
    return sb.ToString();
}

// Режим налёту на велике місто: коротко — місто + райони/напрямки.
// [ppoCities] — міста, де щойно згадали роботу ППО (показуємо банер «🛡 Працює ППО»).
// [ru] — російською (харківський міський канал); основний канал — завжди українською.
static string BuildCityRaidPost(List<Threat> active, List<string> cities, HashSet<string>? ppoCities = null, bool ru = false)
{
    // Стиль локальних каналів («Реальний Київ»): короткі живі рядки по стадії —
    // «🛩 Троєщина», «💥 Гучно», «🇺🇦 Далі на Теремки». Швидкість читання під нальотом.
    var sb = new StringBuilder();
    foreach (var city in cities)
    {
        var near = active.Where(t => NearBigCity(t) == city).OrderBy(t => t.DistKm ?? 1e9).ToList();
        sb.Append("🚨 <b>").Append(H((ru ? CityChannel.RuPlace(city) : city).ToUpper())).AppendLine("</b>");
        if (ppoCities != null && ppoCities.Contains(city)) sb.AppendLine(ru ? "🛡 <b>Работает ПВО</b>" : "🛡 <b>Працює ППО</b>");
        var seen = new HashSet<string>();
        int n = 0;
        foreach (var t in near)
        {
            var line = RaidLine(t, ru);
            if (!seen.Add(line)) continue;
            if (n++ >= 8) { sb.AppendLine("…"); break; }
            sb.AppendLine(line);
        }
        sb.AppendLine();
    }
    return sb.ToString();
}

// Один короткий рядок про ціль у стилі локальних каналів.
static string RaidLine(Threat t, bool ru = false)
{
    var p = ru ? CityChannel.RuPlace(t.LastPlace) : t.LastPlace;
    if (ru) return t.Stage switch
    {
        TrackStage.Impact   => p.Length > 0 ? $"💥 Громко — {H(p)}" : "💥 Громко",
        TrackStage.Passed   => p.Length > 0 ? $"🇺🇦 Дальше на {H(p)}" : "🇺🇦 Пролетела дальше",
        TrackStage.Overhead => p.Length > 0 ? $"⚠️ Над {H(p)}" : "⚠️ Над районом",
        TrackStage.Imminent => p.Length > 0 ? $"❗ На подлёте — {H(p)}" : "❗ На подлёте",
        _ when t.Orbit      => p.Length > 0 ? $"🔄 Кружит — {H(p)}" : "🔄 Кружит",
        _                   => p.Length > 0 ? $"{ThreatParser.Icon(t.Kind)} {H(p)}" : $"{ThreatParser.Icon(t.Kind)} цель",
    };
    return t.Stage switch
    {
        TrackStage.Impact   => p.Length > 0 ? $"💥 Гучно — {H(p)}" : "💥 Гучно",
        TrackStage.Passed   => p.Length > 0 ? $"🇺🇦 Далі на {H(p)}" : "🇺🇦 Пройшла далі",
        TrackStage.Overhead => p.Length > 0 ? $"⚠️ Над {H(p)}" : "⚠️ Над районом",
        TrackStage.Imminent => p.Length > 0 ? $"❗ На підльоті — {H(p)}" : "❗ На підльоті",
        _ when t.Orbit      => p.Length > 0 ? $"🔄 Кружляє — {H(p)}" : "🔄 Кружляє",
        _                   => p.Length > 0 ? $"{ThreatParser.Icon(t.Kind)} {H(p)}" : $"{ThreatParser.Icon(t.Kind)} ціль",
    };
}

// Статус по ТОЧЦІ (місто користувача) для бота (HTML): тихо / ймовірність + найближчі цілі.
string StatusAt(double lat, double lon)
{
    var pt = (lat, lon);
    var list = tracker.Active.Where(t => t.Pos is not null).ToList();
    var a = RiskModel.For(pt, list.Where(t => !t.Approx).Select(t => (t, t.Amount)).ToList());
    var sb = new StringBuilder();
    var near = list.Select(t => (t, km: ThreatGeo.Km(t.Pos!.Value, pt)))
                   .OrderBy(x => x.km).Take(6).ToList();
    sb.AppendLine(DangerStars.Line(StarsAt(lat, lon))).AppendLine(); // ⭐ наскільки небезпечно надворі
    if (near.Count == 0 || near[0].km > 70)
    {
        sb.AppendLine("🟢 <b>Тихо</b> — поруч (70 км) цілей немає");
        if (a.Percent > 0) sb.AppendLine($"🎯 Ймовірність удару: {a.Percent}% · {H(a.Verdict.ToLowerInvariant())}");
    }
    else
    {
        sb.AppendLine($"{RiskDot(a.Percent)} <b>Ймовірність удару: {a.Percent}%</b> — {H(a.Verdict.ToLowerInvariant())}");
        sb.AppendLine("\n<b>Найближчі цілі</b>");
        foreach (var (t, km) in near.Where(x => x.km <= 250))
            sb.AppendLine($"{ThreatParser.Icon(t.Kind)} {H(ThreatTracker.Label(t))}{(t.Amount > 1 ? $" ×{t.Amount}" : "")} — <b>{km:0} км</b> · {ThreatTracker.StageLabel(t)}"
                + (t.LastPlace.Length > 0 ? $"\n      📍 {H(t.PlaceLabel)}" : ""));
    }
    if (carrierUp is { } cu && DateTime.Now - cu < TimeSpan.FromMinutes(60))
        sb.AppendLine($"\n🛫 <b>МіГ-31К у повітрі</b> (зліт о {cu:HH:mm}) — носій «Кинжалів». Будь в укритті, поки не сяде.");
    // ✈ Стратегічна авіація — ракети по всій країні, тож показуємо всім.
    var strat = AirFleet.Lines(DateTime.Now, strategicOnly: true).ToList();
    if (strat.Count > 0)
        sb.AppendLine("\n<b>Стратегічна авіація</b>\n" + string.Join("\n", strat.Select(H)));
    if (AviationFeed.At(lat, lon) is { } av)
        sb.AppendLine($"\n✈ <b>{(av.Planes ? "Тактична авіація" : "Авіація")}{(av.Kab ? " · загроза КАБ" : "")}</b> над твоєю областю"
            + $" (востаннє {av.Last:HH:mm}, каналів: {av.Srcs.Count}). КАБ летить 40–70 км — тримайся укриття.");
    if (AlarmEtaText(lat, lon) is { } eta) sb.AppendLine("\n" + H(eta));
    return sb.ToString();
}

// ⭐ Небезпека надворі в точці (0–5 зірок): ті самі правила, що в застосунку (danger_stars.dart).
DangerStars.Result StarsAt(double lat, double lon)
{
    var obl = OblastGeo.PolyName(lat, lon);
    return DangerStars.For((lat, lon), tracker.Active, AviationFeed.At(lat, lon),
        officialAlarm: obl is not null && ActiveAlarmOblasts.Contains(obl),
        ballistic: BallisticAlert.At(lat, lon, DateTime.Now), ballisticLow: BallisticAlert.IsLow(lat, lon, DateTime.Now));
}

static string RiskDot(int percent) => percent >= 50 ? "🔴" : percent >= 25 ? "🟠" : percent >= 10 ? "🟡" : "🟢";

// ⏰ «Коли орієнтовно тривога тут»: найраніше, коли ціль або група пуску, летячи типовим
// маршрутом, зайде в область місця або підійде ближче 50 км (тоді її зазвичай і оголошують).
// Той самий розрахунок, що в застосунку (alarm_forecast.dart). null — нічого не летить сюди
// або тривога в області вже триває.
string? AlarmEtaText(double lat, double lon)
{
    var place = (lat, lon);
    var obl = OblastGeo.PolyName(lat, lon);
    if (obl is not null && ActiveAlarmOblasts.Contains(obl)) return null;
    var now = DateTime.Now;
    var cands = new List<(List<(double lat, double lon)> route, double kmh, string via, bool forecast)>();
    foreach (var g in LaunchGroups.Active)
    {
        var ahead = g.Rest(now); // уся решта маршруту: тривога тут — саме там, де її ще нема
        cands.Add((ahead, g.Speed, $"пуск з {g.Origin}{(g.Reactive ? " (реакт.)" : "")} ×{g.Left}", true));
    }
    foreach (var t in tracker.Active)
        if (t.Pos is { } tp && t.Kind is ThreatKind.Drone or ThreatKind.Missile or ThreatKind.Target
            && !t.Launch && !t.Down && (!t.Approx || t.CourseTo is not null) && TypicalRoutes.ForTarget(t) is { } r)
            cands.Add((r, ThreatGeo.SpeedKmh(t.Kind, t.Ammo) * 0.85, $"{ThreatTracker.Label(t)} · зараз: {t.PlaceLabel}", false));

    (double min, string via, bool forecast)? best = null;
    foreach (var (route, kmh, via, forecast) in cands)
    {
        if (route.Count < 2 || kmh <= 0) continue;
        double total = TypicalRoutes.LengthKm(route);
        for (double d = 0; d <= total; d += 4)
        {
            var p = TypicalRoutes.At(route, d);
            double km = ThreatGeo.Km(p, place);
            if (km <= 50 || (km < 250 && obl is not null && OblastGeo.PolyName(p.lat, p.lon) == obl))
            {
                double min = d / kmh * 60;
                if (min <= 8 * 60 && (best is null || min < best.Value.min)) best = (min, via, forecast);
                break;
            }
        }
    }
    if (best is not { } b) return null;
    var at = now.AddMinutes(b.min);
    var inStr = b.min < 3 ? "будь-якої хвилини" : b.min < 60 ? $"~{b.min:0} хв" : $"~{(int)(b.min / 60)} год {b.min % 60:0} хв";
    return $"⏰ Тривога тут орієнтовно о {at:HH:mm} ({inStr}) — {b.via}{(b.forecast ? " (прогноз)" : "")}.\nОцінка за типовими маршрутами шахедів.";
}

// Малює поточну карту загроз у PNG: області за ОФІЦІЙНОЮ тривогою (red/yellow),
// цілі — детальні силуети за курсом (як у застосунку), міста з підписами.
// channel=true → нейтральний заголовок для каналу (без дому й «ймовірності»).
// [logo] — файл логотипа в assets/ (міські канали: logo_kyiv.png / logo_kharkiv.png).
async Task<byte[]?> BuildBotMapPng(bool channel = false, (double lat, double lon)? at = null, string? name = null, string? logo = null)
{
    var live = tracker.Active.Where(t => t.Pos is not null).ToList();
    var snap = await OfficialAlerts.FetchFull();
    if (channel)
    {
        var subtitle = $"Тривога: {snap.RedUa.Count} обл · жовтий рівень: {snap.YellowUa.Count} · у повітрі: ~{AirborneNow(live.Sum(t => t.Amount))}";
        return MapImage.Render((HomeLat, HomeLon), live, "WarAlarm · Карта тривог", subtitle, snap.ByPolygon,
            showHome: false, raionLevels: snap.ByRaion, oblastWhole: snap.ByOblastWhole, logo: logo);
    }
    // at — місто користувача бота (своя точка й своя ймовірність); інакше — дім.
    var home = at ?? (HomeLat, HomeLon);
    var a = RiskModel.For(home, live.Where(t => !t.Approx).Select(t => (t, t.Amount)).ToList());
    return MapImage.Render(home, live, $"WarAlarm · {name ?? MyCity}",
        $"Ймовірність удару: {a.Percent}% — {a.Verdict}", snap.ByPolygon,
        showHome: true, raionLevels: snap.ByRaion, oblastWhole: snap.ByOblastWhole, tone: a.Cls);
}

static string KindName(string cat) => cat switch
{
    "shahed" => "Шахед", "missile" => "Ракета", "balist" => "Балістика",
    "kab" => "КАБ", "avia" => "Авіація", _ => "Інше",
};

// Карта зони міського каналу: його області крупно, сусідні притлумлені, міста області.
async Task<byte[]?> BuildCityMap(CityChannel cc)
{
    var live = tracker.Active.Where(t => t.Pos is not null).ToList();
    var snap = await OfficialAlerts.FetchFull();
    // Тривога на ВСЮ область (частина районів біля фронту горить майже завжди — це не новина).
    var whole = snap.ByOblastWhole ?? new Dictionary<string, string>();
    var obl = cc.Info.Oblasts.Where(en => en != "Kiev City").ToList();
    int red = obl.Count(en => whole.TryGetValue(en, out var lv) && lv == "red");
    bool part = red == 0 && obl.Any(snap.ByPolygon.ContainsKey);
    if (obl.Count > 1) red = obl.Count(en => snap.ByPolygon.TryGetValue(en, out var lv) && lv == "red"); // як зафарбовано на карті
    int air = live.Where(cc.InScope).Sum(t => Math.Max(1, t.Amount));
    string alarm = obl.Count > 1
        ? (cc.Ru ? $"Тревога: {red} из {obl.Count} обл" : $"Тривога: {red} з {obl.Count} обл")
        : red > 0 ? (cc.Ru ? "Тревога в области" : "Тривога в області")
        : part ? (cc.Ru ? "Тревога в части районов" : "Тривога в частині районів")
        : (cc.Ru ? "Без тревоги" : "Без тривоги");
    var subtitle = alarm + (cc.Ru ? $" · в зоне целей: ~{air}" : $" · у зоні цілей: ~{air}");
    return MapImage.Render((HomeLat, HomeLon), live, cc.MapTitle, subtitle, snap.ByPolygon,
        showHome: false, raionLevels: snap.ByRaion, oblastWhole: snap.ByOblastWhole, logo: cc.LogoFile,
        view: cc.MapView, focus: cc.Info.Oblasts, towns: cc.TownPoints(), jpeg: true,
        tr: cc.Ru ? CityChannel.RuPlace : null, inZone: cc.InScope);
}

// Детальна ймовірність по ТОЧЦІ (бот, HTML): відсоток + типи + головні чинники.
string RiskAt(double lat, double lon)
{
    var list = tracker.Active.Where(t => t.Pos is not null && !t.Approx).Select(t => (t, t.Amount)).ToList();
    var a = RiskModel.For((lat, lon), list);
    var sb = new StringBuilder();
    sb.AppendLine($"{RiskDot(a.Percent)} <b>Ймовірність удару: {a.Percent}%</b> — {H(a.Verdict.ToLowerInvariant())}");
    if (a.ByKind.Count > 0)
    {
        sb.AppendLine("\n<b>За типами</b>");
        foreach (var kv in a.ByKind.OrderByDescending(k => k.Value))
            sb.AppendLine($"• {KindName(kv.Key)} — {kv.Value}%");
    }
    if (a.Factors.Count > 0)
    {
        sb.AppendLine("\n<b>Головні чинники</b>");
        foreach (var f in a.Factors.Take(4))
            sb.AppendLine($"• {H(f.label)} — {f.distKm:0} км ({f.percent}%)");
    }
    if (a.Percent == 0) sb.AppendLine("\n🟢 Прямих загроз зараз не видно.");
    return sb.ToString();
}

// Чи тривога поруч із ТОЧКОЮ (для персональних сповіщень у боті). Правило як у застосунку
// (alarm_controller.dart): ціль у зоні [radiusKm] навколо точки або ризик ≥ 55 % → тривога.
(bool alarm, string text) AlarmAt(double lat, double lon, double radiusKm)
{
    var pt = (lat, lon);
    // ☄ Загроза балістики в області точки — теж тривога (ракети ще нема, але секунди вирішують).
    var (ballOn, ballFrom) = BallisticAlert.At(lat, lon, DateTime.Now);
    var ballText = "☄ Загроза балістики" + (ballFrom is { } bf ? $" · район пуску: {bf}" : "");
    var list = tracker.Active.Where(t => t.Pos is not null && !t.Approx).ToList(); // приблизні (центр області) — не тривога
    // 💣 Загроза КАБ: авіація на пускових біля міста користувача (у межах дальності КАБ) — тривога лише тим, хто там.
    var kab = AviationFeed.MapZones().Where(z => z.kab && ThreatGeo.Km((z.lat, z.lon), pt) <= z.areaKm)
        .OrderBy(z => ThreatGeo.Km((z.lat, z.lon), pt)).FirstOrDefault();
    if (kab.kab && !ballOn) { ballOn = true; ballText = "💣 Загроза КАБ" + (kab.where is { Length: > 0 } kw ? $" · {kw}" : ""); }
    if (list.Count == 0) return ballOn ? (true, ballText) : (false, "");
    Threat? top = null; double nearest = double.MaxValue;
    foreach (var t in list)
    {
        var d = ThreatGeo.Km(t.Pos!.Value, pt);
        if (d < nearest) { nearest = d; top = t; }
    }
    // Тривога — лише коли ціль ближче за радіус користувача. Раніше ще й «ризик ≥ 55 %»: 28.11 13:06
    // бот надіслав «ТРИВОГА поруч — Деміївка · Реактивний шахед ~15 км · Зона тривоги — 10 км».
    bool alarm = nearest <= radiusKm;
    if (!alarm && ballOn) return (true, ballText);
    string text = top != null ? $"{ThreatTracker.Label(top)} ~{nearest:0} км" : "";
    return (alarm, text);
}

// Розумний аналіз обстановки від справжнього ІІ (Claude/Gemini), якщо ключ заданий.
async Task<string> BuildBotAi()
{
    if (advisor is null)
        return "🤖 ШІ-аналіз не налаштовано (немає ai_api_key у secrets.local.txt).";
    var reply = await advisor.Analyze(BuildSituation());
    return reply is { Length: > 0 } ? "🤖 <b>ШІ-аналіз</b> · " + DateTime.Now.ToString("HH:mm") + "\n\n" + H(reply.Trim())
                                    : BotAiFallback();
}

// Ліміт ШІ: показуємо останню пораду з карти (якщо свіжа), а не порожнє «не відповів».
string BotAiFallback()
{
    if (MapWriter.AiText.Length > 0 && MapWriter.AiAt is { } at && DateTime.Now - at < TimeSpan.FromMinutes(30))
        return "🤖 <b>ШІ-аналіз</b> · " + at.ToString("HH:mm") + "\n\n" + H(MapWriter.AiText.Trim());
    return advisor!.PausedUntil > DateTime.Now
        ? $"😔 Ліміт ШІ вичерпано — знову зможу о {advisor.PausedUntil:HH:mm}."
        : "😔 ШІ не відповів — спробуй трохи згодом.";
}

// ── 🛰 Ціль детально / стеження (бот) ───────────────────────────────────────
// Найближчі до точки цілі (до 250 км): (id, короткий HTML-рядок) — для «🛰 Цілі» у боті.
List<(string id, string text)> TargetsNear(double lat, double lon, int n) =>
    tracker.Active.Where(t => t.Pos is not null)
        .Select(t => (t, km: ThreatGeo.Km(t.Pos!.Value, (lat, lon))))
        .Where(x => x.km <= 250).OrderBy(x => x.km).Take(n)
        .Select(x => (x.t.Id, TargetLine(x.t, x.km))).ToList();

// «🛩 <b>Шахед ×3</b> — 38 км · підліт ~25 хв ⏎ 📍 Бровари · наближається»
string TargetLine(Threat t, double km)
{
    var eta = km / ThreatGeo.SpeedKmh(t.Kind, t.Ammo) * 60;
    return $"{ThreatParser.Icon(t.Kind)} <b>{H(ThreatTracker.Label(t))}{(t.Amount > 1 ? $" ×{t.Amount}" : "")}</b> — {km:0} км"
         + (t.Launch ? "" : $" · підліт ~{(eta < 1 ? "&lt;1" : eta.ToString("0"))} хв")
         + $"\n      📍 {H(t.LastPlace.Length > 0 ? t.PlaceLabel : "місце уточнюється")} · {ThreatTracker.StageLabel(t)}";
}

// Поточна картка цілі за id + її стадія (null — ціль знята / зникла з радарів).
(string text, string stage)? TargetInfo(string id, double lat, double lon) =>
    tracker.Active.FirstOrDefault(t => t.Id == id) is { Pos: not null } t
        ? (TargetText(t, lat, lon, html: true), ThreatTracker.StageLabel(t)) : null;

// html=true — для бота: екрановано, перший рядок жирним.
string TargetText(Threat t, double lat, double lon, bool html = false)
{
    var km = ThreatGeo.Km(t.Pos!.Value, (lat, lon));
    var spd = ThreatGeo.SpeedKmh(t.Kind, t.Ammo);
    var eta = km / spd * 60;
    var lines = new List<string>
    {
        $"🎯 {ThreatTracker.Label(t)}{(t.Amount > 1 ? $" ×{t.Amount}" : "")}",
        $"📍 {t.PlaceLabel} · {ThreatTracker.StageLabel(t)}",
        $"📏 {km:0} км від тебе · підліт ~{(eta < 1 ? "<1" : eta.ToString("0"))} хв (за {spd:0} км/год)",
    };
    if (t.Heading is { } h && !t.Launch)
        lines.Add($"🧭 курс {ThreatGeo.Compass(h)} ({h:0}°){(t.HeadingKnown ? "" : " — оцінка, руху ще не видно")}");
    if (t.AltM is not null || t.AltNote is not null)
        lines.Add($"🛬 висота: {string.Join(" · ", new[] { t.AltM is { } am ? (am >= 1000 ? $"~{am / 1000:0.#} км" : $"~{am:0} м") : null, t.AltNote }.Where(s => s is not null))} (з каналу)");
    if (t.FromName is { Length: > 0 } fn)
        lines.Add(t.Launch ? $"🚀 пуск: {fn}, ціль невідома" : $"↗ звідки: {fn}{(t.FromGuess ? " (оцінка)" : "")}");
    if (t.FlightMin is { } fm && !t.Launch)
    {
        var left = Math.Max(0, fm - (DateTime.Now - t.LaunchAt).TotalMinutes);
        lines.Add($"⏱ політ ~{fm:0.0} хв, лишилось ~{left:0.0} хв");
    }
    string[] srcs; lock (t.Srcs) srcs = t.Srcs.ToArray();
    if (srcs.Length > 0) lines.Add($"📡 джерела ({srcs.Length}): {string.Join(", ", srcs.Take(5).Select(s => "@" + s))}");
    var quiet = (DateTime.Now - t.LastUpdate).TotalMinutes;
    lines.Add($"🕒 оновлено {t.LastUpdate:HH:mm:ss}{(quiet >= 3 ? $" — {quiet:0} хв без нових даних, позиція неточна" : "")}");
    if (html)
    {
        lines = lines.Select(H).ToList();
        lines[0] = "<b>" + lines[0] + "</b>";
    }
    return string.Join("\n", lines);
}

// 📈 Аналітика тривог у МІСЦІ користувача (бот, HTML) — з історії по районах і громадах
// (AreaLog): сьогодні / тиждень / 30 днів, години під тривогою, найнебезпечніша година, ніч,
// що загрожувало поруч. Ті самі дані, що вкладка «Аналітика» в застосунку.
string PlaceStats(double lat, double lon, string name)
{
    var now = DateTime.Now;
    var list = AreaLog.AlarmsAt(lat, lon, now.AddDays(-30));
    var sb = new StringBuilder($"📈 <b>Аналітика тривог</b> · {H(name)}\n\n");
    if (list.Count == 0)
        return sb.Append(AreaLog.HasData
            ? "🟢 За останні 30 днів тривог тут не було."
            : "📈 Ще збираю історію тривог — зазирни трохи згодом.").ToString();
    int Count(DateTime from) => list.Count(x => x.start >= from);
    double Hours(DateTime from) => list.Where(x => x.end > from).Sum(x => (x.end - (x.start > from ? x.start : from)).TotalHours);
    var today = now.Date;
    sb.AppendLine($"📅 Сьогодні: <b>{Count(today)}</b> · за 7 днів: <b>{Count(today.AddDays(-6))}</b> · за 30 днів: <b>{list.Count}</b>");
    sb.AppendLine($"⏱ Під тривогою: сьогодні {Hours(today):0.#} год · за 7 днів {Hours(today.AddDays(-6)):0.#} год");
    var hours = new int[24];
    foreach (var x in list) hours[x.start.Hour]++;
    int peak = Array.IndexOf(hours, hours.Max());
    int night = list.Count(x => x.start.Hour >= 22 || x.start.Hour < 6);
    sb.AppendLine($"⏰ Найчастіше починається о <b>{peak:00}:00</b> · вночі (22–06) — {night * 100 / list.Count}%");
    var avg = TimeSpan.FromMinutes(list.Average(x => (x.end - x.start).TotalMinutes));
    sb.AppendLine($"⌛ Середня тривога — {(avg.TotalHours >= 1 ? $"{(int)avg.TotalHours} год {avg.Minutes} хв" : $"{avg.Minutes} хв")}");
    var last = list[^1];
    sb.AppendLine(last.end >= now.AddMinutes(-1)
        ? $"🔴 Зараз тривога — з {last.start:HH:mm}"
        : $"🕓 Остання: {last.start:dd.MM HH:mm}–{last.end:HH:mm}");
    var notes = AreaLog.NotesAt(lat, lon, now.AddDays(-30));
    var byKind = notes.Where(n => n.Kind != "impact").GroupBy(n => n.Kind).OrderByDescending(g => g.Count()).ToList();
    if (byKind.Count > 0)
    {
        sb.AppendLine("\n<b>Загрози поруч (25 км) за 30 днів</b>");
        foreach (var g in byKind.Take(5)) sb.AppendLine($"• {AreaKind(g.Key)} — {g.Count()}");
    }
    int booms = notes.Count(n => n.Kind == "impact");
    if (booms > 0) sb.AppendLine($"💥 Повідомлень про вибухи поруч: {booms}");
    return sb.ToString();
}

static string AreaKind(string k) => k switch
{
    "Drone" => "🛸 БпЛА", "Kab" => "💣 КАБ", "Ballistic" => "☄ Балістика / швидкісні цілі", "Missile" => "🚀 Ракети",
    "Shelling" => "⚠️ Обстріл", _ => "❔ Інше",
};

// Офіційні тривоги для бота (HTML): область користувача + країна (free feed vadimklimenko).
async Task<string> BuildBotAlertsAt(double lat, double lon)
{
    var snap = await OfficialAlerts.FetchFull();
    var poly = OblastGeo.PolyName(lat, lon);
    var region = H(OblastGeo.Region(lat, lon));
    // Саме тут: тривога на всю область або в районі цієї точки (а не «десь в області»).
    var lvl = snap.LevelAt(lat, lon);
    var raion = OblastGeo.RaionAt(lat, lon) is { } rn && poly is not null && !(snap.ByOblastWhole?.ContainsKey(poly) ?? false) ? H(rn) : region;
    bool elsewhere = lvl is null && poly is not null && snap.ByPolygon.ContainsKey(poly);
    var sb = new StringBuilder($"🚨 <b>Офіційні тривоги</b> · {DateTime.Now:HH:mm}\n\n");
    sb.AppendLine(lvl switch
    {
        "red"    => $"🔴 <b>{raion} — ТРИВОГА!</b>\n➤ Прямуй в укриття.",
        "yellow" => $"🟡 <b>{raion}</b> — жовтий рівень тривоги\n➤ Прямуй в укриття.",
        _ when elsewhere => $"🟢 <b>{region}</b> — тут тривоги немає, вона в інших районах області",
        _        => $"🟢 <b>{region}</b> — тривоги немає",
    });
    sb.AppendLine($"\n🇺🇦 По країні: 🔴 {snap.RedUa.Count} · 🟡 {snap.YellowUa.Count} обл.");
    if (snap.RedUa.Count > 0) sb.AppendLine("🔥 " + RedList(snap));
    return sb.ToString();
}

// Рассылает тревогу во все подключённые каналы (падение одного не роняет остальные).
async Task Alert(AlarmInfo info)
{
    foreach (var n in notifiers)
        try { await n.Notify(info); } catch (Exception ex) { Console.Error.WriteLine("notify fail: " + ex.Message); }
}

// Необязательный секрет (без запроса в консоли, в отличие от Secret()).
string? SecretOpt(string key) => secrets != null && secrets.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

// ── Один сигнал на налёт + отбой (без повторных пушей) ────────────────────────
// Первая угроза городу = пуш+сирена. Дальше во время налёта — ТОЛЬКО консоль, телефон
// молчит (никаких «каждые 5 минут»). При «відбій» — один спокойный зелёный пуш,
// но лишь если тревога длилась дольше 90 сек (чтобы не дёргать на «угроза→сразу чисто»).
var alarmSince = new Dictionary<string, DateTime>();
var seenMsgs = new Dictionary<string, DateTime>(); // для дедупа одинаковых постов

async Task Notify(string zone, AlarmInfo info, bool clear)
{
    if (clear)
    {
        if (alarmSince.TryGetValue(zone, out var since))
        {
            alarmSince.Remove(zone);
            if (DateTime.Now - since >= TimeSpan.FromSeconds(OtboiMinSec))
            {
                LogAlarm(zone, info with { Clear = true });
                await Alert(info with { Clear = true });
            }
        }
        return;
    }
    if (!alarmSince.ContainsKey(zone))
    {
        alarmSince[zone] = DateTime.Now;
        LogAlarm(zone, info);
        await Alert(info); // первый сигнал налёта: консоль + сирена + пуш
    }
    else
        Ui.Line(ConsoleColor.DarkYellow, $"   ↳ [{info.Time}] {info.Source} · {info.Headline}  (триває тривога — телефон мовчить)");
}

// Пишет каждую тревогу/отбой в alarms.csv (для команды `stats`).
void LogAlarm(string zone, AlarmInfo info)
{
    try
    {
        var tag = info.Clear ? "clear" : info.Urgent ? "urgent" : "alarm";
        var head = info.Headline.Replace("\"", "'");
        File.AppendAllText("alarms.csv",
            $"{DateTime.Now:yyyy-MM-dd},{DateTime.Now:HH:mm:ss},{zone},{info.Kind},{tag},\"{head}\"\n");
    }
    catch { /* лог не критичен */ }
}

// ── Тест оповещения:  dotnet run -- push ────────────────────────────────────
if (args.Length >= 1 && args[0].Equals("push", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("📲 Отправляю тестовую тревогу во все каналы (консоль + сирена + push)...");
    await Alert(new AlarmInfo(DateTime.Now.ToString("HH:mm:ss"), "@test",
        "🔴 ТЕСТ · загроза у ТВОЄМУ районі 🛩 → Салтівський",
        "Це перевірка WarAlarm. Якщо телефон дзвонить — звʼязок працює. 🇺🇦", ThreatKind.Drone, true));
    await Task.Delay(2000); // дать пушу/сирене уйти
    Console.WriteLine("✅ Отправлено. Проверь телефон (и звук ПК).");
    return;
}

// ── Режим DUMP: вытянуть последние посты канала для анализа формата ───────────
//   dotnet run -- dump <канал> [сколько]
//   пример:  dotnet run -- dump napramok 40
if (args.Length >= 2 && args[0].Equals("dump", StringComparison.OrdinalIgnoreCase))
{
    var uname = args[1].TrimStart('@');
    var count = args.Length >= 3 && int.TryParse(args[2], out var n) ? n : 30;
    Console.WriteLine($"⬇ Тяну последние {count} постов из @{uname} ...\n");

    var resolved = await client.Contacts_ResolveUsername(uname);
    var channel = resolved.chats.Values.OfType<Channel>().FirstOrDefault();
    if (channel is null)
    {
        Console.WriteLine("❌ Публичный канал не найден по этому имени.");
        return;
    }

    var history = await client.Messages_GetHistory(channel, limit: count);
    foreach (var msg in history.Messages.OfType<Message>().Reverse())
    {
        if (string.IsNullOrWhiteSpace(msg.message)) continue;
        Console.WriteLine($"[{msg.date:dd.MM HH:mm}] ────────────────────────");
        Console.WriteLine(msg.message.Replace("\r", "").Trim());
        Console.WriteLine();
    }
    Console.WriteLine("✅ Готово. Скопируй посты сюда — соберём под них парсер.");
    return;
}

// ── Вступить в ЗАКРЫТЫЙ канал по инвайту + показать приватные каналы (ID + посты) ─
//   dotnet run -- joininvite <hash|ссылка t.me/+hash>
if (args.Length >= 2 && args[0].Equals("joininvite", StringComparison.OrdinalIgnoreCase))
{
    var hash = Regex.Match(args[1], @"([A-Za-z0-9_-]{12,})\s*$").Groups[1].Value;
    try { await client.Messages_ImportChatInvite(hash); Console.WriteLine($"✅ Вступив за інвайтом ({hash})."); }
    catch (Exception ex) { Console.WriteLine("ℹ import: " + ex.Message + " (можливо, вже учасник)"); }
    var dialogs = await client.Messages_GetAllDialogs();
    Console.WriteLine("\n📜 Приватні канали (без @username) — ID · назва · приклади постів:");
    foreach (var ch in dialogs.chats.Values.OfType<Channel>().Where(c => string.IsNullOrEmpty(c.username)))
    {
        Console.WriteLine($"\n  ID={ch.ID}  «{ch.title}»");
        try
        {
            var hist = await client.Messages_GetHistory(ch, limit: 5);
            foreach (var msg in hist.Messages.OfType<Message>().Reverse())
            {
                if (string.IsNullOrWhiteSpace(msg.message)) continue;
                var t = msg.message.Replace("\r", "").Replace("\n", " ⏎ ").Trim();
                Console.WriteLine("     · " + (t.Length > 160 ? t[..160] : t));
            }
        }
        catch (Exception ex) { Console.WriteLine("     (історія недоступна: " + ex.Message + ")"); }
    }
    return;
}

// ── Режим CHANNELS: список каналов, на которые ты подписан (с @username) ──────
//   dotnet run -- channels [фильтр]
if (args.Length >= 1 && args[0].Equals("channels", StringComparison.OrdinalIgnoreCase))
{
    var filter = args.Length >= 2 ? args[1] : null;
    Console.WriteLine("📜 Твои каналы (@username · название):\n");
    var dialogs = await client.Messages_GetAllDialogs();
    foreach (var ch in dialogs.chats.Values.OfType<Channel>()
                 .OrderBy(c => c.title, StringComparer.CurrentCultureIgnoreCase))
    {
        if (filter != null && ch.title?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) != true) continue;
        var u = ch.username is { Length: > 0 } name ? "@" + name : "(без username)";
        Console.WriteLine($"  {u,-26} {ch.title}");
    }
    Console.WriteLine("\n✅ Скопируй @username нужного и запусти:  dotnet run -- dump @username 50");
    return;
}

// ── Режим CHECK: свежие посты всех каналов через тревогу (не ждать налёта) ────
//   dotnet run -- check
if (args.Length >= 1 && args[0].Equals("check", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"🔎 Тягну свежие посты из каналов, прогоняю тревогу под район «{MyDistrict}»...\n");
    var sources = Enumerable.Empty<(string uname, string kind)>();
    if (WatchKharkiv) sources = sources.Concat(khChannels.Select(u => (uname: u, kind: "kh")));
    if (WatchKyiv) sources = sources.Concat(kyChannels.Select(u => (uname: u, kind: "ky")));
    sources = sources.Concat(uaChannels.Select(u => (uname: u, kind: "ua")));
    int total = 0, hits = 0;

    foreach (var (uname, kind) in sources)
    {
        Channel? channel = null;
        try
        {
            var resolved = await client.Contacts_ResolveUsername(uname);
            channel = resolved.chats.Values.OfType<Channel>().FirstOrDefault();
        }
        catch (Exception ex) { Console.WriteLine($"⚠ @{uname}: {ex.Message}\n"); continue; }
        if (channel is null) { Console.WriteLine($"⚠ @{uname}: не найден\n"); continue; }

        Console.WriteLine($"── @{uname} ──");
        foreach (var msg in (await client.Messages_GetHistory(channel, limit: 12)).Messages.OfType<Message>().Reverse())
        {
            if (string.IsNullOrWhiteSpace(msg.message)) continue;
            total++;
            var t = msg.message.Replace("\n", " ").Trim();
            if (t.Length > 66) t = t[..63] + "…";

            if (kind != "ua")
            {
                var e = kind == "kh" ? KharkivMonitor.Analyze(msg.message, MyDistrict) : KyivMonitor.Analyze(msg.message);
                if (e.Signal == KhSignal.News) continue;
                var (emoji, label) = KharkivMonitor.Verdict(e);
                var place = e.Places.Count > 0 ? " → " + string.Join(", ", e.Places) : "";
                Console.WriteLine($"  {emoji} {label}{place}   «{t}»");
                if (e.Alarm) hits++;
                // Рисуем карту по свежим новостям (тот же путь, что и live).
                var zone = kind == "kh" ? "Харків" : "Київ";
                tracker.Ingest(e, zone, DateTime.Now);
                if (e.Signal is KhSignal.AlarmOff or KhSignal.Clear) tracker.Sweep(zone);
            }
            else
            {
                var events = ThreatParser.Parse(msg.message);
                bool hasAllClear = events.Any(e => e.Kind == ThreatKind.AllClear);
                bool hasDrones = events.Any(e => e.Kind is ThreatKind.Drone or ThreatKind.Target);
                if (hasAllClear) tracker.SweepUaClear(events);
                tracker.SweepUaOblasts(events); // і відбій, і нові дрони в одному «шматку» — обидва

                foreach (var ev in events)
                {
                    tracker.IngestUa(ev, DateTime.Now); // на карту — вся країна
                    var rel = ThreatParser.Relevance(ev, MyOblast, MyCity);
                    if (rel == RelLevel.None) continue;
                    Console.WriteLine($"  {(rel == RelLevel.City ? "🔴 твоє місто" : "🟠 твоя область")} {ev.City ?? ev.Oblast}   «{t}»");
                    if (rel == RelLevel.City) hits++;
                }
            }
        }
        Console.WriteLine();
    }

    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
    Console.WriteLine($"Σ свежих постов: {total} · сигналов для тебя: {hits}");
    Console.WriteLine(hits > 0
        ? "✅ Тревога работает — это уже прилетало по свежим постам."
        : "✅ Каналы читаются, парсер жив. Сейчас релевантных угроз нет — это хорошо.");
    Console.WriteLine($"🗺  Карта нарисована по свежим новостям: {Path.GetFullPath(MapPath)}");
    Console.WriteLine(tracker.Active.Count == 0
        ? "   (зараз активних цілей у новинах немає → карта показує «чисто»)"
        : $"   (активних цілей: {tracker.Active.Count} — відкрий карту в браузері)");
    return;
}

// ── Режим LISTEN (по умолчанию): слушаем каналы в реальном времени ───────────
// UpdateManager сам собирает users/chats и гарантирует порядок обновлений.
// Объявляем заранее: на manager ссылается локальная функция OnUpdate.
UpdateManager manager = null!;
manager = client.WithUpdateManager(OnUpdate, "updates.state");

// Проверка подписок: на какие нужные каналы аккаунт НЕ подписан (иначе live не придёт).
try
{
    var subscribed = (await client.Messages_GetAllDialogs()).chats.Values
        .OfType<Channel>().SelectMany(ChannelNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var needed = new List<string>();
    if (WatchKharkiv) needed.AddRange(khChannels);
    if (WatchKyiv) needed.AddRange(kyChannels);
    needed.AddRange(uaChannels);
    needed.AddRange(powerChannels);
    needed.AddRange(launchChannels);
    var missing = needed.Where(u => !subscribed.Contains(u)).ToList();
    if (missing.Count > 0)
        Ui.Line(ConsoleColor.Yellow, "⚠ НЕ підписаний на: " + string.Join(", ", missing.Select(u => "@" + u)) + " — по ним live не прийде! Вступи в них.");
    else
        Ui.Line(ConsoleColor.Green, "✅ Підписки в порядку — усі потрібні канали на місці.");
    // 📡 Каталог джерел (neptun.in.ua/dzherela): скільки з них реально приходить.
    var hubMissing = SourceCatalog.All.Keys.Where(u => !subscribed.Contains(u)).ToList();
    SourceCatalog.Missing = hubMissing.ToArray();
    // Повний список — у файл (консоль показує лише перші 12): посилання, щоб швидко підписатись.
    try { File.WriteAllLines("sources_missing.txt", hubMissing.Select(u => $"https://t.me/{u}")); } catch { }
    Ui.Line(hubMissing.Count == 0 ? ConsoleColor.Green : ConsoleColor.Yellow,
        $"📡 Джерела: підписаний на {SourceCatalog.All.Count - hubMissing.Count}/{SourceCatalog.All.Count}"
        + (hubMissing.Count > 0 ? " · без підписки: " + string.Join(", ", hubMissing.Take(12).Select(u => "@" + u)) + (hubMissing.Count > 12 ? "…" : "") : ""));
    // ➕ Нові джерела каталогу — підписуємось самі (auto_join=0 у settings.local.txt вимикає): по одному раз на
    // 40 с (Telegram лімітує вступи) і одразу без звуку, щоб телефон власника не дзвонив від 20 нових каналів.
    if (hubMissing.Count > 0 && cfg.GetValueOrDefault("auto_join", "1") != "0")
        _ = Task.Run(async () =>
        {
            int joined = 0;
            foreach (var u in hubMissing.Take(25))
            {
                try
                {
                    var res = await client.Contacts_ResolveUsername(u);
                    if (res.chats.Values.OfType<Channel>().FirstOrDefault() is not { } jc) continue;
                    await client.Channels_JoinChannel(jc);
                    try
                    {
                        await client.Account_UpdateNotifySettings(new InputNotifyPeer { peer = jc },
                            new InputPeerNotifySettings { flags = InputPeerNotifySettings.Flags.has_mute_until, mute_until = new DateTime(2038, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
                    }
                    catch (Exception mex) { Console.Error.WriteLine($"⚠ без звуку @{u}: {mex.Message}"); }
                    joined++;
                    SourceCatalog.Missing = SourceCatalog.Missing.Where(x => !x.Equals(u, StringComparison.OrdinalIgnoreCase)).ToArray();
                    Ui.Line(ConsoleColor.Green, $"➕ Підписався на джерело @{u} (без звуку)");
                }
                catch (RpcException rex) when (rex.Code == 420)
                {
                    Ui.Line(ConsoleColor.DarkYellow, $"⏸ Telegram просить зачекати ({rex.X} с) — решту джерел підпишу після перезапуску");
                    break;
                }
                catch (Exception jex) { Console.Error.WriteLine($"⚠ підписка @{u}: {jex.Message}"); }
                await Task.Delay(TimeSpan.FromSeconds(40));
            }
            if (joined > 0) Ui.Line(ConsoleColor.Green, $"📡 Нових джерел: +{joined}");
        });
}
catch (Exception ex)
{
    // Не критично, але мовчати не можна: інакше «не підписаний» висить зі старого запуску.
    Ui.Line(ConsoleColor.DarkYellow, "⚠ Перевірка підписок не вдалась: " + ex.Message);
    try { File.WriteAllText("sources_check_error.txt", $"{DateTime.Now:HH:mm:ss} {ex}"); } catch { }
}

Console.WriteLine();
Ui.Line(ConsoleColor.Cyan, "═══════════ WarAlarm · живий режим ═══════════");
Console.WriteLine($"🏠 Дім: {MyDistrict} р-н, {MyCity}    🏙 Київ: {(WatchKyiv ? "стежу" : "вимк")}");
Ui.Line(ConsoleColor.Gray, "🔴/🟠 сирена+пуш · 🟡/🟢 сусід. район (тихіше) · ✅ відбій · Ctrl+C — вихід");
Console.WriteLine($"🗺  Карта загроз: {Path.GetFullPath(MapPath)}  (відкрий у браузері)");
Console.WriteLine();
// Тёплый старт: сразу восстановить актуальную картину из свежих постов, чтобы карта
// при открытии не была пустой до следующего поста. Сбой сети — просто пустая карта.
try { await WarmStart(); }
catch (Exception ex)
{
    Ui.Line(ConsoleColor.DarkYellow, "⚠ тёплий старт пропущено: " + ex.Message);
    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // фолбэк: стартова (пуста) карта
}

// Фоновый пульс трекера: раз в секунду пересчитывает ETA/стадии, «пикает» на подлёте
// с нужной частотой, гасит пролетевшие цели и обновляет карту.
_ = Task.Run(async () =>
{
    while (true)
    {
        await Task.Delay(1000);
        try
        {
            var ups = tracker.Tick(DateTime.Now, hub.ListCaps(DateTime.Now), hub.LastListAt, hub.ListTimes(DateTime.Now));
            bool dirty = false;
            foreach (var u in ups)
            {
                dirty = true;
                if (OperatingSystem.IsWindows()) SirenSound.PlayStage(u.Sound, u.Threat.Kind);
                if (u.StageChanged)
                    Ui.Line(u.Threat.Stage == TrackStage.Passed ? ConsoleColor.Green : ConsoleColor.Red,
                            $"   ⏱ {u.Note}");
            }
            // ☢️ Вийшов час радіаційної небезпеки без нових згадок → знімаємо (відбій).
            if (nuclearUntil is { } nu && DateTime.Now >= nu && MapWriter.NuclearJson.Contains("\"active\":true"))
            {
                nuclearUntil = null;
                MapWriter.NuclearJson = "{\"active\":false}";
                Ui.Line(ConsoleColor.Green, "☢️ Радіаційна небезпека — знято (немає нових повідомлень).");
                dirty = true;
            }
            if (AirFleet.Sweep(DateTime.Now)) dirty = true; // літаки сіли / давно мовчать
            // Тиша теж пишеться раз на хвилину: час стану — ознака, що сервер живий (сайт, застосунок і сторож дивляться на нього).
            if (dirty || tracker.Active.Count > 0 || Watchdog.Idle > TimeSpan.FromSeconds(60)) MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        }
        catch { /* пульс не должен ронять слушателя */ }
    }
});

Watchdog.Start(TimeSpan.FromMinutes(5)); // 🐕 карту не пишуть 5 хв — процес завис

// ── Сторож зв'язку (keepalive + автоперепідключення) ─────────────────────────
// Пасивний слухач сам НЕ переконектиться, якщо сокет тихо обірвався (як 11.09 о 20:20):
// процес живий, карту малює, але Telegram-повідомлень не отримує — «сліпе» зависання.
// Раз на 2 хв робимо легкий виклик Updates_GetState(): він (а) як пінг тримає з'єднання,
// (б) якщо канал мертвий — примушує WTelegram перепідключитися. Плюс попереджаємо в
// консоль/лог, якщо оновлень немає підозріло довго.
_ = Task.Run(async () =>
{
    int fails = 0;
    while (true)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        try
        {
            await client.Updates_GetState();   // keepalive + форсує реконект, якщо зв'язок впав
            lastTgActivity = DateTime.Now;
            fails = 0;
        }
        catch (Exception ex)
        {
            fails++;
            Ui.Line(ConsoleColor.Yellow, $"⚠ keepalive ({fails}): " + ex.Message + " — пробую перепідключитися…");
            try { await client.LoginUserIfNeeded(); } catch (Exception e2) { Console.Error.WriteLine("⚠ reconnect fail: " + e2.Message); }
            // Клієнт WTelegram інколи «зависає» намертво (мережа падала — NetworkUnreachable),
            // і жоден in-process реконект не рятує. Після ~6 хв мертвого зв'язку виходимо з
            // кодом 2 — start.bat крутить у циклі й підніме СВІЖИЙ процес із чистим конектом.
            if (fails >= 3)
            {
                Console.Error.WriteLine("⛔ Зв'язок мертвий 6+ хв — перезапускаю процес (start.bat підніме).");
                Environment.Exit(2);
            }
        }
        var idle = DateTime.Now - lastTgActivity;
        if (idle > TimeSpan.FromMinutes(20))
            Ui.Line(ConsoleColor.Yellow, $"⚠ {idle.TotalMinutes:0} хв без даних від Telegram — зв'язок міг обірватися.");
    }
});

await Task.Delay(-1); // работаем, пока не закроют

// Усі @username каналу: основний + додаткові («t.me/kyiv_airdef, also @ua994»). Telegram може
// віддати основним ІНШЕ ім'я, і тоді канал із каталогу не впізнавався (ні підписка, ні пости).
static IEnumerable<string> ChannelNames(Channel c)
{
    if (c.username is { Length: > 0 } u) yield return u;
    if (c.usernames is { } all) foreach (var n in all) if (n.username is { Length: > 0 } x && x != c.username) yield return x;
}

// Ім'я каналу для розбору: те, під яким ми його знаємо (каталог / наші списки), інакше основне.
string? KnownName(Channel c)
{
    var names = ChannelNames(c).ToList();
    return names.FirstOrDefault(n => SourceCatalog.Get(n) is not null || khChannels.Contains(n) || kyChannels.Contains(n)
                                     || uaChannels.Contains(n) || powerChannels.Contains(n) || launchChannels.Contains(n))
           ?? names.FirstOrDefault();
}

// ✏️ Канал дописав у свій пост «не фіксується / впав / мінус» — гасимо цілі, які поставив цей пост.
void OnEdit(Message em)
{
    string? uname = null;
    try { if (manager.UserOrChat(em.peer_id) is Channel ch) uname = KnownName(ch); } catch { }
    if (uname is null || SourceCatalog.Get(uname) is not { } si) return;
    (string text, List<((double lat, double lon) pos, ThreatKind kind)> marks, DateTime at) memo;
    lock (postMemo) if (!postMemo.TryGetValue((si.User, em.id), out memo)) return;
    var now = DateTime.Now;
    if (now - memo.at > TimeSpan.FromMinutes(30) || memo.marks.Count == 0) return;
    var old = memo.text.Split('\n').Select(l => l.Trim()).ToHashSet();
    var added = string.Join("\n", em.message.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !old.Contains(l)));
    lock (postMemo) postMemo[(si.User, em.id)] = memo with { text = em.message };
    if (added.Length == 0) return;
    bool lost = Regex.IsMatch(added, @"не\s+фікс|не\s+фиксир|перестал\w*\s+фиксир|перестав\w*\s+фікс|зник\w*\s+з\s+радар|пропал\w*\s+с\s+радар", RegexOptions.IgnoreCase);
    bool shot = !lost && (Slang.ShotCount(added) is not null || Regex.IsMatch(added, @"(?<!\p{L})(?:впав|впала|упал|упала|збит\w*|сбит\w*|мінус|минус)(?!\p{L})", RegexOptions.IgnoreCase));
    if (!lost && !shot) return;
    int n = 0;
    foreach (var (pos, kind) in memo.marks)
        if (tracker.MarkShot(pos, kind, 1, now, si.User, lost) is not null) n++;
    if (n == 0) return;
    Ui.Line(ConsoleColor.Green, $"✏️ [{now:HH:mm:ss}] @{uname} дописав «{added.Replace("\n", " ")[..Math.Min(40, added.Length)]}» — {(lost ? "загублено" : "збито")} цілей: {n}");
    MapWriter.Write(MapPath, tracker, MyDistrict, now);
}

// ── обработка одного обновления ──────────────────────────────────────────────
async Task OnUpdate(Update update)
{
    lastTgActivity = DateTime.Now; // будь-який апдейт = зв'язок живий (для сторожа)
    if (update is UpdateEditMessage { message: Message em } && !string.IsNullOrEmpty(em.message))
    {
        try { OnEdit(em); } catch (Exception ex) { Console.Error.WriteLine("⚠ edit: " + ex.Message); }
        return;
    }
    // UpdateNewChannelMessage наследуется от UpdateNewMessage — одна ветка ловит оба.
    if (update is not UpdateNewMessage { message: Message m } || string.IsNullOrEmpty(m.message))
        return;

    // username + ID канала-источника (ID нужен для приватных каналов без username)
    string? uname = null, title = null;
    long chId = 0;
    try { if (manager.UserOrChat(m.peer_id) is Channel ch) { uname = KnownName(ch); title = ch.title; chId = ch.ID; } }
    catch { /* неизвестный peer — пропустим */ }
    bool isUaPrivate = chId != 0 && privateUaIds.Contains(chId); // приватна Розвідка неба тощо
    var src = uname is { Length: > 0 } ? "@" + uname : title ?? "?";
    var time = m.date.ToLocalTime().ToString("HH:mm:ss"); // m.date — UTC, а лог — київський
    var oneLine = m.message.Replace("\n", " ").Trim();
    if (chId != 0) Journal.Post(uname ?? title ?? chId.ToString(), m.id, m.date.ToLocalTime(), m.message); // 📒 кожен пост — у журнал
    // 📈 Тривоги по районах і громадах — історія для аналітики будь-якого місця.
    if (string.Equals(uname, AreaLog.Channel, StringComparison.OrdinalIgnoreCase)) AreaLog.Ingest(m.message, m.date.ToLocalTime());
    // Після перезапуску Telegram досилає пропущене: старий пост — у журнал/історію (вище),
    // але не як жива ціль, тривога чи балістика «зараз» (усе нижче рахує час як DateTime.Now).
    if (DateTime.UtcNow - m.date > TimeSpan.FromMinutes(10))
    {
        Ui.Line(ConsoleColor.DarkGray, $"·  [{m.date.ToLocalTime():HH:mm:ss}] {src} — старий пост (досилка після паузи), пропускаю");
        return;
    }

    // Канал лише з каталогу джерел (не з наших спец-парсерів) — хабу ПОТРІБНІ повтори
    // з різних каналів: саме так він підтверджує ціль. Дедуп для нього не робимо.
    var hubSrc = SourceCatalog.Get(uname);

    // Лише перевірені джерела: каталог моніторів, місцеві монітори Києва/Харкова, канали з налаштувань
    // (ua/private/launch). Акаунт Reader підписаний на сотні каналів і груп — новини, погодні чати,
    // сімейні групи; «Загроза балістики з Брянська» там (переслане, жарт, вчорашнє) піднімало тривогу
    // для всіх (26.11 00:22 і 14:19 — у жодному каналі моніторингу балістики тоді не було).
    bool trustedSrc = hubSrc is not null || isUaPrivate || IsLaunchTitle(title)
        || uname != null && (khChannels.Contains(uname) || kyChannels.Contains(uname) || uaChannels.Contains(uname) || launchChannels.Contains(uname));
    if (!trustedSrc && BallisticAlert.Classify(m.message) != BallisticAlert.Kind.None)
        Ui.Line(ConsoleColor.DarkGray, $"·  [{time}] {src} — про балістику, але не канал моніторингу: пропускаю");
    // ✈ Тактична авіація / загроза КАБ → зона над областю (не з нашого ж новинного каналу).
    if (trustedSrc && !string.Equals(uname, channelName?.TrimStart('@'), StringComparison.OrdinalIgnoreCase))
    {
        var avFallback = hubSrc is { Tier: not SourceTier.Aggregator } hs ? hs.Oblasts
            : uname != null && khChannels.Contains(uname) ? new[] { "Харківська" }
            : uname != null && kyChannels.Contains(uname) ? new[] { "Київська" }
            : Array.Empty<string>();
        // 🌙 «Що вночі»: оцінка й прогнози на ніч від УСІХ моніторів, не лише від каналу пусків.
        if (!cityChannels.Any(c => string.Equals(c.Handle.TrimStart('@'), uname, StringComparison.OrdinalIgnoreCase))
            && EveningOutlook.Feed(uname ?? title, m.message, DateTime.Now, avFallback))
        {
            MapWriter.OutlookJson = EveningOutlook.Json(LaunchedTonight(DateTime.Now));
            Ui.Line(ConsoleColor.Magenta, $"🌙 [{time}] {src} · прогноз на ніч");
        }
        if (AviationFeed.Ingest(m.message, avFallback, src, DateTime.Now))
            Ui.Line(ConsoleColor.DarkYellow, $"✈  [{time}] {src} · авіація/КАБ — {string.Join(", ", AviationFeed.Active.Select(z => z.Canon + (z.Kab ? " (КАБ)" : "")))}");
        // ✈ Ту-22М3 / Ту-95МС / Ту-160 (і тактична над морями): де, куди, фаза — до пусків.
        if (AirFleet.Ingest(m.message, src, DateTime.Now))
        {
            foreach (var l in AirFleet.Lines(DateTime.Now)) Ui.Line(ConsoleColor.DarkYellow, $"✈  [{time}] {src} · {l}");
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        }

        // ☄ Балістика летить лічені хвилини: «чисто по балістиці» знімає її одразу,
        // «вибухи у Києві» — та, що летіла туди, уже долетіла (не «летить» після вибухів).
        // Регіональний агрегатор (@veselyy_pivden — південь) знімає лише свої області, а не всю країну.
        var ballLocal = hubSrc is { Oblasts.Length: > 0 and <= 4 } hl ? hl.Oblasts : avFallback;
        int ballGone = 0;
        // «Чисто по ракетах» — Х-22/32 (летять 5–10 хв) уже долетіли / збиті (12.12: висіли після «чисто» до другої хвилі).
        if (ThreatTracker.MissileClearNow(m.message)) ballGone += tracker.ClearFastMissiles(DateTime.Now);
        if (ThreatTracker.BallisticClearNow(m.message)) ballGone += tracker.ClearBallistic(ballLocal);
        else if (Regex.Match(m.message, @"вибух\w*\s+(?:у|в|на)\s+([А-ЯІЇЄҐ][\p{L}'’ʼ\-]+)") is { Success: true } vm
                 && ThreatGeo.ResolveLocative(vm.Groups[1].Value) is { } vp)
            ballGone = tracker.LandBallistic((vp.lat, vp.lon), DateTime.Now);
        else if (Regex.IsMatch(m.message, @"вибух\w*\s+(?:у|в)\s+столиц", RegexOptions.IgnoreCase))
            ballGone = tracker.LandBallistic(TypicalRoutes.Kyiv, DateTime.Now);
        if (ballGone > 0)
        {
            Ui.Line(ConsoleColor.Green, $"☄  [{time}] {src} · балістику знято з карти: {ballGone}");
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        }
        // ☄ Загроза балістики / її відбій / «працює вороже ППО» → тривога по областях
        // (бот, застосунок, міські й новинний канали). Наші ж міські канали не читаємо.
        if (!cityChannels.Any(c => string.Equals(c.Handle.TrimStart('@'), uname, StringComparison.OrdinalIgnoreCase)))
            await BallisticWatch(m.message, avFallback, src, time, ballLocal);
    }
    bool hubOnly = hubSrc is not null && !isUaPrivate && !(uname != null &&
        ((WatchKharkiv && khChannels.Contains(uname)) || (WatchKyiv && kyChannels.Contains(uname))
         || uaChannels.Contains(uname) || powerChannels.Contains(uname) || launchChannels.Contains(uname)));

    // Дедуп: одинаковый текст из разных каналов за короткое окно — обрабатываем один раз
    // (частый случай: репост/копипаста одной и той же угрозы). Так не пищит дважды.
    if (!hubOnly && SeenRecently(oneLine)) return;

    // ── ☢️ РАДІАЦІЙНА/ЯДЕРНА НЕБЕЗПЕКА — найвищий пріоритет над усім ──────────────
    // Тільки з наших моніторених каналів і лише за явним сигналом (NuclearMention).
    bool isLaunchCh = (uname != null && launchChannels.Contains(uname)) || IsLaunchTitle(title);
    bool fromOurChannel = isUaPrivate || isLaunchCh || (uname != null &&
        (khChannels.Contains(uname) || kyChannels.Contains(uname) || uaChannels.Contains(uname)));
    if (fromOurChannel && NuclearMention(m.message))
    {
        bool wasActive = nuclearUntil is { } nu && DateTime.Now < nu;
        nuclearUntil = DateTime.Now.AddMinutes(30); // тримаємо активним; кожна нова згадка продовжує
        var msg = oneLine.Length > 160 ? oneLine[..160] : oneLine;
        var ms = ((DateTimeOffset)DateTime.UtcNow).ToUnixTimeMilliseconds();
        MapWriter.NuclearJson = $"{{\"active\":true,\"msg\":\"{msg.Replace("\\", "\\\\").Replace("\"", "\\\"")}\",\"ts\":{ms}}}";
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // одразу у Firebase → застосунок
        Ui.Line(ConsoleColor.Red, $"☢️ [{time}] {src} · РАДІАЦІЙНА/ЯДЕРНА НЕБЕЗПЕКА · {oneLine}");
        if (!wasActive) // сигнал і пуш — один раз на активацію (не спамимо на кожен репост)
        {
            if (OperatingSystem.IsWindows()) SirenSound.PlayNuclear();
            await Notify("UA", new AlarmInfo(time, src,
                "☢️ РАДІАЦІЙНА НЕБЕЗПЕКА! Зайдіть у приміщення, зачиніть вікна й двері, вимкніть вентиляцію. Подалі від вікон. Йод — лише за вказівкою ДСНС. Слухайте офіційні джерела.",
                oneLine, ThreatKind.Unknown, true, Silent: false), clear: false);
        }
        return;
    }

    // ── 🚀 Канал пусків (@ukraine_pyxx): хвилі пусків шахедів + «скільки в повітрі» ─
    if (isLaunchCh)
    {
        // 🌙 Вечірня оцінка загроз («По загрозах на цю ніч», «Ймовірність застосування…»).
        if (EveningOutlook.Ingest(m.message, DateTime.Now))
        {
            MapWriter.OutlookJson = EveningOutlook.Json(LaunchedTonight(DateTime.Now));
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
            Ui.Line(ConsoleColor.Magenta, $"🌙 [{time}] {src} · оцінка загроз на ніч оновлена");
            return;
        }
        if (LaunchFeed.ParseLaunch(m.message) is { } lb)
        {
            lastBatch = lb; lastBatchAt = DateTime.Now; PublishAir();
            lock (launchLog) launchLog.Add((DateTime.Now, lb));
            LaunchGroups.Add(lb, DateTime.Now); // групи вилітають на карті й летять типовим маршрутом
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
            var at = lb.When is { } w ? $" о {w}" : "";
            var rows = lb.Items.Select(i => $"• {i.Origin} — {i.N}{(i.Reactive ? " (реакт.)" : "")}{LaunchRouteHint(i)}").ToList();
            var myRows = lb.Items.Select(i => $"• {i.Origin} — {i.N}{(i.Reactive ? " (реакт.)" : "")}{LaunchRouteHint(i, personal: true)}").ToList();
            int react = lb.Items.Where(i => i.Reactive).Sum(i => i.N);
            var head = $"🚀 Пуск ~{lb.Total} шахедів{at}" + (react > 0 ? $" (з них реактивних {react})" : "");
            Ui.Line(ConsoleColor.Red, $"🚀 [{time}] {src} · {head}");
            var etaHome = AlarmEtaText(tracker.Home.lat, tracker.Home.lon);
            await Alert(new AlarmInfo(time, src, head, string.Join("\n", myRows) + "\nЛетять на Україну — стежте за картою."
                                      + (etaHome is null ? "" : "\n\n" + etaHome),
                                      ThreatKind.Drone, Urgent: false, Info: true));
            if (channelPoster is not null)
                await channelPoster.Post($"<b>{H(head)}</b>\n{H(string.Join("\n", rows))}\n\n⚠️ Летять на Україну — стежте за картою.\n\n{ChannelFoot()}", null);
            return;
        }
        if (LaunchFeed.ParseAirborne(m.message) is int air)
        {
            airReported = air; airReportedAt = DateTime.Now; PublishAir();
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // число одразу в застосунок
            Ui.Line(ConsoleColor.Yellow, $"🛸 [{time}] {src} · у повітрі зараз ~{air} (оцінка моніторів)");
            return;
        }
        if (!LaunchMention(m.message) && !NuclearMention(m.message) && !Slang.CarrierLanded(m.message))
        {
            Ui.Line(ConsoleColor.DarkGray, $"·  [{time}] {src} — коментар/рух, пропуск");
            return;
        }
        // ракети/балістика — далі звичайним детектором пусків
    }

    // ── 🛫 МіГ-31К сів — загроза «Кинжалів» минула ───────────────────────────────
    if (fromOurChannel && Slang.CarrierLanded(m.message))
    {
        bool wasUp = carrierUp is not null;
        carrierUp = null;
        MapWriter.CarrierJson = "";
        MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        Ui.Line(ConsoleColor.Green, $"🛬 [{time}] {src} · МіГ-31К сів");
        if (wasUp)
        {
            await Notify("UA", new AlarmInfo(time, src, "🛬 МіГ-31К сів — загрози «Кинжалів» від нього вже нема", oneLine, ThreatKind.Ballistic, false, Info: true), clear: false);
            if (channelPoster is not null)
                await channelPoster.Post($"🛬 <b>МіГ-31К сів</b>\nЗагрози «Кинжалів» від нього вже нема. Слідкуйте за картою.\n\n{ChannelFoot()}", null);
        }
        return;
    }

    // ── 🚀 ПУСКИ (ракети/КАБ/ШАХЕДИ) / зліт носіїв / ракетна небезпека — попередження ─
    // «Очікуємо близько 36 крилатих ракет», «Загалом у повітрі вже близько 30 ракет» — розмір хвилі: більше на карті разом не буде.
    if (fromOurChannel && Slang.MissileWave(m.message) is { } wave) tracker.NoteMissileLaunch(wave, DateTime.Now);
    // «Загроза застосування ракет Х-22/32» — «ракета» без типу далі летить 3500 км/г, а не як крилата 800.
    if (fromOurChannel && Slang.Kh22Mention(m.message)) tracker.NoteKh22(DateTime.Now);
    if (fromOurChannel && LaunchMention(m.message))
    {
        bool recent = lastLaunch is { } ll && (DateTime.Now - ll) < TimeSpan.FromMinutes(3);
        lastLaunch = DateTime.Now;
        // Заголовок за типом: «ПУСКИ КАБ» або «ПУСКИ РАКЕТ», а не все разом; «ЗЛІТ МіГ-31К» — окремо.
        var lCount = LaunchCount(m.message);
        var (head, lKind, advice) = Slang.LaunchInfo(m.message, lCount);
        var icon = head.StartsWith("ЗЛІТ") ? "🛫" : lKind == ThreatKind.Kab ? "💣" : "🚀";
        var txt = oneLine.Length > 200 ? oneLine[..200] : oneLine;
        Ui.Line(ConsoleColor.Red, $"{icon} [{time}] {src} · {head} · {oneLine}");
        if (head == "ЗЛІТ МіГ-31К")
        {
            carrierUp = DateTime.Now;
            MapWriter.CarrierJson = $"{{\"name\":\"МіГ-31К\",\"up\":true,\"ts\":{((DateTimeOffset)DateTime.UtcNow).ToUnixTimeMilliseconds()}}}";
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        }
        // КАБ і «авіація заходить на пуски» — загроза однієї прифронтової області, а не всієї країни: в
        // основний канал (його читають усі) не пишемо, пуш власнику — лише коли КАБ-зона біля дому. Хто в
        // зоні — дізнається з бота (AlarmAt: «💣 Загроза КАБ») і міського каналу своєї області.
        bool kabLocal = lKind == ThreatKind.Kab;
        if (!recent && kabLocal)
        {
            bool nearHome = AviationFeed.MapZones().Any(z => z.kab && ThreatGeo.Km((z.lat, z.lon), (HomeLat, HomeLon)) <= z.areaKm + 30);
            if (nearHome)
                await Notify("UA", new AlarmInfo(time, src, $"{icon} {head}! {advice}", txt, lKind, true, Silent: false), clear: false);
            else
                Ui.Line(ConsoleColor.DarkGray, $"{icon} [{time}] {src} · {head} — не твоя область: без пушу й посту в основний канал");
        }
        else if (!recent)
        {
            // Зліт Ту-95/160 і «очікуємо пуски» — до ракет ще година-дві: без сирени (11.12 06:11 «зліт 5 Ту-160»
            // будив усіх як «ПУСК ~5 РАКЕТ»). Сирена — коли пуски вже є.
            bool calm = head.StartsWith("ЗЛІТ Ту", StringComparison.Ordinal) || head.StartsWith("ОЧІКУЮТЬСЯ", StringComparison.Ordinal);
            if (OperatingSystem.IsWindows() && !calm) SirenSound.PlayStage(TrackSound.Imminent, lKind);
            await Notify("UA", new AlarmInfo(time, src, $"{icon} {head}! {advice}", txt, lKind, !calm, Silent: calm), clear: false);
            if (channelPoster is not null)
                await channelPoster.Post(
                    $"{icon} <b>{(calm ? "" : "УВАГА — ")}{H(head)}</b>\n<blockquote>{H(CleanQuote(txt))}</blockquote>\n{H(advice)}\n\n{ChannelFoot()}", null, silent: calm);
        }
        // не return — у пості можуть бути й цілі; хай далі теж розпарситься
    }

    // ── 🔌 Світло (відключення/відновлення) → окреме оповіщення (без сирени) ─────
    if (uname != null && powerChannels.Contains(uname))
    {
        var pe = PowerMonitor.Analyze(m.message, MyDistrict);
        var msg = oneLine.Length > 180 ? oneLine[..180] : oneLine;
        static string J(string x) => x.Replace("\\", "\\\\").Replace("\"", "\\\"");
        void SetPower(bool off, string area)
        {
            var ms = ((DateTimeOffset)DateTime.UtcNow).ToUnixTimeMilliseconds();
            // groupsOff — черги всього Києва, що зараз без світла (застосунок показує список).
            MapWriter.PowerJson = $"{{\"status\":\"{(off ? "off" : "on")}\",\"area\":\"{J(area)}\",\"msg\":\"{J(msg)}\",\"ts\":{ms}"
                + $",\"groupsOff\":[{string.Join(",", kyivOff)}],\"at\":\"{J(kyivOffAt ?? "")}\"}}";
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // одразу у Firebase → застосунок
        }
        static string L(IEnumerable<int> g) => string.Join(", ", g);

        if (pe.Kind == PowerKind.Groups)
        {
            // ── Світло по ВСЬОМУ Києву: оновлюємо, які черги зараз без світла ──────
            if (pe.GroupsStillOff is { Length: > 0 } still)
            {   // повний знімок «залишаються відключеними» + щойно вимкнені
                kyivOff.Clear(); kyivOff.UnionWith(still); kyivOff.UnionWith(pe.GroupsOff); kyivOff.ExceptWith(pe.GroupsOn);
            }
            else { kyivOff.ExceptWith(pe.GroupsOn); kyivOff.UnionWith(pe.GroupsOff); }
            kyivOffAt = pe.When ?? DateTime.Now.ToString("HH:mm");
            var at = pe.When is { } w ? $" о {w}" : "";

            bool myOff = PowerGroup > 0 && pe.GroupsOff.Contains(PowerGroup);
            bool myOn  = PowerGroup > 0 && pe.GroupsOn.Contains(PowerGroup);
            var lines = new List<string>();
            if (pe.GroupsOn.Length > 0)  lines.Add($"🔋 Вмикають: {L(pe.GroupsOn)}");
            if (pe.GroupsOff.Length > 0) lines.Add($"🪫 Вимикають: {L(pe.GroupsOff)}");
            lines.Add(kyivOff.Count > 0 ? $"⚫ Зараз без світла черги: {L(kyivOff)}" : "✅ Усі черги зі світлом");

            var head = myOff ? $"🪫 Твоя група {PowerGroup} — вимикають світло{at}"
                     : myOn  ? $"🔋 Твоя група {PowerGroup} — вмикають світло{at}"
                     : $"💡 Світло в Києві{at}";
            SetPower(kyivOff.Count > 0, "Київ");
            await Alert(new AlarmInfo(time, src, head, string.Join("\n", lines), ThreatKind.Unknown, Urgent: false, Power: true));
            if (channelPoster is not null)
                await channelPoster.Post($"💡 <b>Світло в Києві{H(at)}</b>\n{H(string.Join("\n", lines))}\n\n<i>🤖 WarAlarm</i>", null, silent: true);
            if (CityOf("Київ") is { } kc) // і в київський канал (лише Київ)
                await kc.Post($"💡 <b>Світло{H(at)}</b>\n{H(string.Join("\n", lines))}\n\n{kc.Foot}", null, silent: true);
            return;
        }

        if (pe.Kind is PowerKind.Off or PowerKind.On)
        {
            var off = pe.Kind == PowerKind.Off;
            var icon = off ? "🔌" : "💡";
            var word = off ? "Відключення світла" : "Світло відновлюють";
            var area = pe.MyArea ? $"{pe.Area} (твій район)" : pe.Area;
            SetPower(off, area);
            await Alert(new AlarmInfo(time, src, $"{icon} {word} — {area}", oneLine, ThreatKind.Unknown, Urgent: false, Power: true)); // пуш + консоль
            if (channelPoster is not null) // і в канал (район без «твій»)
                await channelPoster.Post($"{icon} <b>{H(word)} — {H(pe.Area)}</b>\n{H(CleanQuote(msg))}\n\n<i>🤖 WarAlarm</i>", null, silent: true);
            if (CityOf("Київ") is { } kc)
                await kc.Post($"{icon} <b>{H(word)} — {H(pe.Area)}</b>\n{H(CleanQuote(msg))}\n\n{kc.Foot}", null, silent: true);
        }
        else
            Ui.Line(ConsoleColor.DarkGray, $"💡 [{time}] {src} · {(pe.Kind == PowerKind.Schedule ? "графік відключень" : "новина про світло")} (тихо)");
        return;
    }

    // ── Харьковские каналы → монитор до района ────────────────────────────────
    if (WatchKharkiv && uname != null && khChannels.Contains(uname))
    {
        if (PpoMention(m.message) && !Slang.EnemyPpoMention(m.message)) ppoSeen["Харків"] = DateTime.Now;
        await HandleKh(KharkivMonitor.Analyze(m.message, MyDistrict), src, time, "Харків");
        return;
    }

    // ── Киевские каналы → монитор по городу (ты бываешь в Киеве) ───────────────
    if (WatchKyiv && uname != null && kyChannels.Contains(uname))
    {
        if (PpoMention(m.message) && !Slang.EnemyPpoMention(m.message)) ppoSeen["Київ"] = DateTime.Now;
        await HandleKh(KyivMonitor.Analyze(m.message), src, time, "Київ");
        return;
    }

    // ── Всеукраинский (вкл. приватную Розвідку неба по ID) → город/область ─────
    if (isUaPrivate || (uname != null && uaChannels.Contains(uname)))
    {
        var events = ThreatParser.Parse(m.message);
        if (events.Count == 0) return;

        bool hasAllClear = events.Any(e => e.Kind == ThreatKind.AllClear);
        bool hasDrones = events.Any(e => e.Kind is ThreatKind.Drone or ThreatKind.Target);

        // Отбой в посте: с областью — гасим её, без области — всю страну
        if (hasAllClear)
        {
            tracker.SweepUaClear(events);
        }
        // Радар шлёт «кусками» — новый пост обновляет ТОЛЬКО свои области:
        // старые дроны этих областей гасим, остальные по стране остаются.
        if (hasDrones)
        {
            tracker.SweepUaOblasts(events);
        }

        bool drew = false;
        foreach (var ev in events)
        {
            if (ev.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(ev.Raw)) continue; // лише загроза: ракети ще нема
            var uu = tracker.IngestUa(ev, DateTime.Now) // на карту — вся країна
                     // «балістика з Курська» без цілі — пуск: коло досяжності з району пуску
                     ?? (ev.Kind == ThreatKind.Ballistic && ev.City == null ? tracker.IngestLaunch(ev, DateTime.Now) : null);
            if (uu is { } u0)
            {
                drew = true;
                lock (u0.Threat.Srcs) u0.Threat.Srcs.Add(src.TrimStart('@'));
            }
            var rel = ThreatParser.Relevance(ev, MyOblast, MyCity);
            if (rel == RelLevel.None) continue;
            var head = $"{(rel == RelLevel.City ? "🔴 твоє місто" : "🟠 твоя область")} {ThreatParser.Icon(ev.Kind)} {ev.City ?? ev.Oblast}";
            if (rel == RelLevel.City)
                await Notify(MyCity, new AlarmInfo(time, src, head, oneLine, ev.Kind, true), clear: false);
            else
                Ui.Line(ConsoleColor.Yellow, $"[{time}] {src} · {head}  (тихо)");
        }
        if (drew || hasAllClear || hasDrones) { MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); await MaybeAi(false); }
        return;
    }

    // ── 📡 Усі інші канали моніторингу з каталогу → хаб (розбір + звірка джерел) ──
    if (hubOnly)
    {
        await HandleHub(hubSrc!, m.message, src, time, m.id);
        return;
    }

    // прочие каналы — не наши
}

// ── ☄ Загроза балістики по областях ─────────────────────────────────────────
string BallText() => $"☄️ <b>Загроза балістики</b>{(ballPostFrom != null ? $" · район пуску: {H(ballPostFrom)}" : "")}\n"
    + $"{H(string.Join(", ", ballPostObl))}\n"
    + (ballLaunchLine is { } bl ? $"{H(bl)}\nУ укриття, до відбою не виходь." : "Пуску ще немає — будь ближче до укриття.") + $"\n\n{ChannelFoot()}";

// 🚀 Балістика вже летить (мітка з хаба: «Балістична ракета курсом на Сумщину», «повз Глухів»): пост загрози
// в основному каналі правимо на «Є пуск», міські канали своєї області / зони загрози — пост зі звуком.
async Task BallisticLaunched(Threat t, DateTime now)
{
    if (now - ballLaunchAt < TimeSpan.FromMinutes(3)) return; // залп — один пост
    ballLaunchAt = now;
    var p = t.Pos!.Value;
    var region = OblastGeo.Region(p.lat, p.lon);
    var en = OblastGeo.PolyName(p.lat, p.lon);
    var place = t.LastPlace is { Length: > 0 } lp ? lp : region;
    Ui.Line(ConsoleColor.Red, $"🚀 Пуск балістики: {place} ({region})");
    foreach (var cc in cityChannels)
        if (cc.BallisticLaunchPost(place, region, en, now) is { } lpost) await cc.Post(lpost, null, silent: false);
    if (channelPoster is null) return;
    ballLaunchLine = $"🚀 Є пуск: балістика — {place}{(place.Contains(region) ? "" : $" ({region})")}";
    if (ballPostId is { } bid && now - lastBallNews < TimeSpan.FromMinutes(20)) await channelPoster.Edit(bid, BallText());
    else
    {
        lastBallNews = now; ballPostFrom = t.FromName; ballPostObl = new List<string> { region };
        ballPostId = await channelPoster.Post(BallText(), null);
        ballEndId = null; ballEndPpo.Clear(); ballEndClear.Clear();
    }
}

// «Загроза балістики з Брянська» → тривога в областях (бот, застосунок, канали);
// «Відбій загрози балістики» і «працює вороже ППО» її знімають (ППО — кажемо про це).
async Task BallisticWatch(string text, string[] localCanon, string src, string time, string[]? cancelLocal = null)
{
    var now = DateTime.Now;
    var kind = BallisticAlert.Classify(text);
    if (kind == BallisticAlert.Kind.None)
    {
        // «Балістика на Канів» там, де загрозу знизили до 2 ⭐, — знову повна.
        if (BallisticAlert.Restore(text, now) is { Length: > 0 } up)
        {
            Ui.Line(ConsoleColor.Red, $"📈 [{time}] {src} · балістика летить — загроза знову повна: {BallisticAlert.Names(up)}");
            MapWriter.Write(MapPath, tracker, MyDistrict, now);
        }
        return;
    }
    bool ppo = kind == BallisticAlert.Kind.EnemyPpo;
    if (kind == BallisticAlert.Kind.Threat)
    {
        var scope = BallisticAlert.ScopeOf(localCanon, text, now);
        if (scope.Length == 0) { Ui.Line(ConsoleColor.DarkYellow, $"☄  [{time}] {src} · загроза балістики — не знаю, яких областей (без району пуску)"); return; }
        var from = BallisticAlert.SiteOf(text)?.name;
        var fresh = BallisticAlert.Raise(scope, from, src, now, text);
        if (fresh.Length == 0) return; // та сама загроза ще діє (перепост) — уже сказали
        Ui.Line(ConsoleColor.Red, $"☄  [{time}] {src} · ЗАГРОЗА БАЛІСТИКИ{(from != null ? $" ({from})" : "")} → {BallisticAlert.Names(fresh)}");
        MapWriter.Write(MapPath, tracker, MyDistrict, now); // застосунок: state.ballThreat
        foreach (var cc in cityChannels)
            if (cc.BallisticPost(from, fresh, now) is { } bp) await cc.Post(bp, null, silent: false);
        if (channelPoster is not null)
        {
            if (now - lastBallNews > TimeSpan.FromMinutes(5) || ballPostId is null)
            {
                lastBallNews = now; ballPostFrom = from; ballPostObl = BallisticAlert.Names(fresh).Split(", ").ToList(); ballLaunchLine = null;
                ballPostId = await channelPoster.Post(BallText(), null);
                ballEndId = null; ballEndPpo.Clear(); ballEndClear.Clear();
            }
            else
            {
                // Ще області до тієї самої загрози (перепост з ширшим переліком) — дописуємо в той самий пост.
                var add = BallisticAlert.Names(fresh).Split(", ").Where(n => !ballPostObl.Contains(n)).ToList();
                ballPostFrom ??= from;
                if (add.Count > 0) { ballPostObl.AddRange(add); await channelPoster.Edit(ballPostId.Value, BallText()); }
            }
        }
        return;
    }
    // Відбій / вороже ППО: названі / свої області; «ППО в Курську» — загрози з Курська; загальне — усі.
    var cscope = BallisticAlert.CancelScope(cancelLocal ?? localCanon, text);
    if (kind == BallisticAlert.Kind.Lower)
    {
        // «Поки чисто / без цілей» — загроза діє, але знижена до 2 ⭐ (без постів у канали — між ракетами залпу так пишуть щохвилини).
        var low = BallisticAlert.Lower(cscope, now);
        if (low.Length > 0)
        {
            Ui.Line(ConsoleColor.DarkYellow, $"📉 [{time}] {src} · поки чисто — загрозу балістики знижено до 2⭐: {BallisticAlert.Names(low)}");
            MapWriter.Write(MapPath, tracker, MyDistrict, now);
        }
        return;
    }
    // Де балістика вже летіла — «вороже ППО» знімає як звичайний відбій, без «схоже, це не пуски по нас».
    var flown = ppo ? BallisticAlert.FlownIn(cscope, now) : Array.Empty<string>();
    var gone = BallisticAlert.Cancel(cscope, ppo, now, text);
    if (gone.Length > 0)
    {
        Ui.Line(ConsoleColor.Green, $"{(ppo ? "🛡" : "🟢")} [{time}] {src} · {(ppo ? "працює вороже ППО" : "відбій")} — загрозу балістики знято: {BallisticAlert.Names(gone)}{(flown.Length > 0 ? $" (там летіла: {BallisticAlert.Names(flown)})" : "")}");
        MapWriter.Write(MapPath, tracker, MyDistrict, now);
        if (channelPoster is not null)
        {
            // Усе, що знімає загрозу за ці хвилини, — в одному пості (правкою).
            bool newEnd = ballEndId is null || now - ballEndAt >= TimeSpan.FromMinutes(20);
            if (newEnd) { ballEndPpo.Clear(); ballEndClear.Clear(); }
            var gp = gone.Except(flown).ToArray();
            foreach (var (part, list) in new[] { (ppo ? gp : gone, ppo ? ballEndPpo : ballEndClear), (ppo ? gone.Intersect(flown).ToArray() : Array.Empty<string>(), ballEndClear) })
                if (part.Length > 0)
                    foreach (var n in BallisticAlert.Names(part).Split(", ")) if (!ballEndPpo.Contains(n) && !ballEndClear.Contains(n)) list.Add(n);
            var sb = new StringBuilder();
            if (ballEndPpo.Count > 0)
                sb.Append($"🛡 <b>Працює вороже ППО</b>\nЗагрозу балістики знято — схоже, це не пуски по нас ({H(string.Join(", ", ballEndPpo))}).\n");
            if (ballEndClear.Count > 0)
                sb.Append(ballEndPpo.Count > 0 ? $"🟢 Відбій загрози: {H(string.Join(", ", ballEndClear))}\n"
                                               : $"🟢 <b>Відбій загрози балістики</b>\n{H(string.Join(", ", ballEndClear))}\n");
            if (ballEndPpo.Count > 0) sb.Append("До офіційного відбою — уважно.\n");
            sb.Append('\n').Append(ChannelFoot());
            if (!newEnd && ballEndId is { } eid) await channelPoster.Edit(eid, sb.ToString());
            else { ballEndId = await channelPoster.Post(sb.ToString(), null, silent: true); ballEndAt = now; }
        }
    }
    else if (ppo) Ui.Line(ConsoleColor.DarkGray, $"🛡 [{time}] {src} · працює вороже ППО (загрози балістики не було)");
    foreach (var cc in cityChannels)
        if (BallEndCityPost(cc, ppo, gone, flown, cscope, now) is { } post) await cc.Post(post, null, silent: true);
}

// Пост у міський канал, коли загрозу балістики зняли (відбій / вороже ППО).
static string? BallEndCityPost(CityChannel cc, bool ppo, string[] gone, string[] flown, string[] scope, DateTime now)
{
    var mine = gone.Intersect(cc.Info.Oblasts).ToArray();
    // Відбій — лише коли в зоні каналу загрози вже ніде немає (5.12 03:47: зняли Черкащину, а
    // по Києву ще летіло — у канал Києва пішов «🟢 Відбій»).
    string? Clear() => mine.Length > 0 && !BallisticAlert.AnyIn(cc.Info.Oblasts, now) ? cc.BallisticClearPost() : null;
    if (!ppo) return Clear();
    // По зоні вже летіла балістика (10.12 20:19 — 8 ракет по Києву) — «схоже, це не пуски по нас» неправда: просто відбій.
    if (mine.Any(flown.Contains)) return Clear();
    // Вороже ППО з місцевого каналу зони — кажемо й без загрози (чути/видно пуски з Бєлгорода).
    bool local = scope.Intersect(cc.Info.Oblasts).Any();
    return mine.Length > 0 || local ? cc.EnemyPpoPost(mine.Length > 0, now) : null;
}

// ── 📡 Хаб джерел: розбір повідомлення каталогу → звірка → карта/сповіщення ─────
async Task HandleHub(SourceInfo si, string text, string src, string time, int msgId = 0)
{
    var now = DateTime.Now;
    var r = hub.Process(si, text, now);
    Journal.Hub(si.User, msgId, r); // 📒 що зрозуміли з поста (для розбору помилок)
    MapWriter.SourcesJson = hub.Json(now); // статистика джерел свіжа з кожним повідомленням (піде з найближчим Write)
    var oneLine = text.Replace("\n", " ").Trim();
    if (oneLine.Length > 90) oneLine = oneLine[..90] + "…";
    // «мінус», «-1», «кружляє» — про останню ціль цього каналу.
    bool statusChanged = false;
    foreach (var s in r.Statuses)
    {
        var hit = s.Circling ? tracker.MarkCircling(s.Pos, s.Kind, now) : tracker.MarkShot(s.Pos, s.Kind, s.Shot, now, si.User, s.Lost);
        if (hit is null) continue;
        statusChanged = true;
        Ui.Line(s.Circling ? ConsoleColor.Yellow : ConsoleColor.Green,
            $"{(s.Circling ? "🔄" : "🎯")} [{time}] {src} · {ThreatTracker.Label(hit)} · {hit.LastPlace} — {(s.Circling ? "кружляє" : hit.Down ? (s.Lost ? "зникла" : "збито") : $"мінус, лишилось ×{hit.Amount}")}");
    }
    if (r.MissilesDone)
        statusChanged |= tracker.SweepWhere(t => t.Kind == ThreatKind.Missile && now - t.LastUpdate > TimeSpan.FromMinutes(1)).Count > 0;
    if (statusChanged && r.Verdict != HubVerdict.Confirmed) MapWriter.Write(MapPath, tracker, MyDistrict, now);
    switch (r.Verdict)
    {
        case HubVerdict.Status:
            return;

        case HubVerdict.Noise or HubVerdict.News or HubVerdict.Unplaced:
            Ui.Line(ConsoleColor.DarkGray, $"·  [{time}] {src} — {r.Note}");
            return;

        case HubVerdict.AllClear:
            // Відбій від місцевого спостерігача: прибираємо «затихлі» (>2 хв) цілі ЙОГО області.
            // Без області (агрегатор) — лише в журнал: загальний відбій дає офіційний API.
            // Але не там, де офіційна тривога ще діє: «Отбой» дніпровського каналу (29.11 08:42) — про Дніпро,
            // а шахеди біля Павлограда й Синельникового летіли далі (знімало 8 бортів).
            int gone = 0;
            var stillAlarm = LaunchGroups.InAlarm;
            if (r.ClearOblast is { } co && co != "*")
                gone = tracker.SweepWhere(t => t.Zone == "UA" && t.Oblast != null
                    && string.Equals(t.Oblast, co, StringComparison.OrdinalIgnoreCase)
                    && now - t.LastUpdate > TimeSpan.FromMinutes(2)
                    && !(stillAlarm is not null && t.Pos is { } sp && stillAlarm(sp.lat, sp.lon))).Count;
            Ui.Line(ConsoleColor.Green, $"✅ [{time}] {src} · відбій{(r.ClearOblast is { } o && o != "*" ? $" ({o})" : "")}{(gone > 0 ? $" — прибрано цілей: {gone}" : "")}");
            if (gone > 0) { MapWriter.SourcesJson = hub.Json(now); MapWriter.Write(MapPath, tracker, MyDistrict, now); }
            return;

        case HubVerdict.Ballistic:
            Ui.Line(ConsoleColor.Red, $"☄ [{time}] {src} · {r.Note}");
            // Названо район пуску («з Курська») — на карту коло досяжності з точки пуску.
            // «Загроза балістики» — лише попередження: ракети ще немає, кола теж.
            if (!r.ThreatOnly && ThreatParser.FromOf(text) is { } bFrom
                && tracker.IngestLaunch(new ThreatEvent(ThreatKind.Ballistic, null, null, 1,
                       WeaponCatalog.Match(text) is { } bw ? WeaponCatalog.DisplayName(bw) : null, text, bFrom), now) is { } lu)
            {
                lock (lu.Threat.Srcs) lu.Threat.Srcs.Add(si.User);
                MapWriter.Write(MapPath, tracker, MyDistrict, now);
            }
            // Пуш лише коли стосується тебе: місцевий канал твоєї області або назване твоє місто.
            bool mine = si.Oblasts.Contains(MyOblast, StringComparer.OrdinalIgnoreCase)
                        || text.Contains(MyCity[..Math.Min(MyCity.Length, 4)], StringComparison.OrdinalIgnoreCase);
            bool recentBall = lastBallistic is { } lb && now - lb < TimeSpan.FromMinutes(5);
            if (mine && !recentBall)
            {
                lastBallistic = now;
                await Notify(MyCity, new AlarmInfo(time, src, r.ThreatOnly ? BallisticThreatText : "☄ БАЛІСТИКА ЛЕТИТЬ — в укриття!", oneLine, ThreatKind.Ballistic, true), clear: false);
            }
            return;

        case HubVerdict.Pending:
            Ui.Line(ConsoleColor.DarkYellow, $"…  [{time}] {src} · {oneLine}  (чекаю 2-ге джерело)");
            return;
    }

    // Підтверджені цілі → трекер (карта / застосунок / ризик).
    bool drew = false;
    foreach (var he in r.Confirmed)
    {
        // Уточнили тип («Ціль» → шахед): прибираємо стару «Ціль» у цьому місці, щоб не двоїлась.
        if (he.Ev.Kind != ThreatKind.Target)
            tracker.SweepWhere(t => t.Zone == "UA" && t.Kind == ThreatKind.Target && t.LastPlace == he.Place);
        if (tracker.IngestUa(he.Ev, now, (he.Place, he.Pos.lat, he.Pos.lon)) is not { } up) continue;
        drew = true;
        if (up.Threat.Kind == ThreatKind.Ballistic && !up.Threat.Launch && up.Threat.Pos is not null && ballLaunchSeen.Add(up.Threat.Id))
            await BallisticLaunched(up.Threat, now);
        lock (up.Threat.Srcs) foreach (var s in he.Sources) up.Threat.Srcs.Add(s);
        var tag = he.Sources.Count > 1 ? $"✓{he.Sources.Count} джерела" : $"✓{si.Label}";
        var rel = ThreatParser.Relevance(he.Ev, MyOblast, MyCity);
        var head = $"{ThreatParser.Icon(he.Ev.Kind)} {he.Place}{(he.Ev.Count > 1 ? $" ×{he.Ev.Count}" : "")} · {tag}";
        if (rel == RelLevel.City && he.Fresh)
            await Notify(MyCity, new AlarmInfo(time, src, $"🔴 твоє місто {head}", oneLine, he.Ev.Kind, true), clear: false);
        else
            Ui.Line(he.Fresh ? ConsoleColor.Yellow : ConsoleColor.DarkYellow, $"📡 [{time}] {src} · {head}{(rel == RelLevel.Oblast ? "  (твоя область)" : "")}");
    }
    if (msgId != 0)
        lock (postMemo)
        {
            postMemo[(si.User, msgId)] = (text, r.Confirmed.Select(he => (he.Pos, he.Ev.Kind)).ToList(), now);
            if (postMemo.Count > 3000)
                foreach (var k in postMemo.Where(kv => now - kv.Value.at > TimeSpan.FromMinutes(40)).Select(kv => kv.Key).ToList()) postMemo.Remove(k);
        }
    // Нове повне зведення каналу-списку: його старі мітки, яких у зведенні вже нема, — геть (18.12 «Славгород ×2» 27 хв).
    if (r.FullList && tracker.SweepWhere(t => { lock (t.Srcs) return Polygon.ListStale(hub, t, now); }).Count > 0) drew = true;
    if (drew)
    {
        MapWriter.SourcesJson = hub.Json(now);
        MapWriter.Write(MapPath, tracker, MyDistrict, now);
        await MaybeAi(false);
    }
}

// 📡 Відповідь бота «Джерела» (HTML): скільки каналів, хто дав найбільше.
string BuildSourcesText()
{
    var top = hub.Top(8);
    var sb = new StringBuilder($"📡 <b>Джерела</b> · {SourceCatalog.All.Count} каналів моніторингу\n");
    if (hub.Pending > 0) sb.AppendLine($"⏳ Чекають підтвердження: {hub.Pending}");
    var notSub = SourceCatalog.Missing;
    sb.AppendLine(notSub.Length == 0 ? "✅ Підписка на всі джерела є"
        : $"⚠️ Без підписки ({notSub.Length}): " + string.Join(", ", notSub.Take(15).Select(u => "@" + H(u))) + (notSub.Length > 15 ? "…" : ""));
    sb.AppendLine();
    if (top.Count == 0) sb.AppendLine("🤫 Поки що тихо — цілей з каналів ще не було.");
    else
    {
        sb.AppendLine("<b>Хто дав найбільше</b>");
        for (int i = 0; i < top.Count; i++)
            sb.AppendLine($"{i + 1}. @{H(top[i].user)} — ✅ {top[i].s.Confirmed} · 🥇 {top[i].s.First} · 🎯 {top[i].s.Threats}");
        sb.AppendLine("<i>✅ підтверджено · 🥇 першим · 🎯 цілей</i>");
    }
    sb.AppendLine();
    sb.Append("ℹ️ Офіційні, розвідка й місцеві про свій регіон — одразу; решта — після 2-го джерела.");
    return sb.ToString();
}

// Оффлайн-прогін хаба на зібраних постах: показує, що він робить з кожним.
void RunSourcesDemo(string path)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не знайдено файл: {path}"); return; }
    var demoHub = new SourceHub();
    string? ch = null;
    var t0 = DateTime.Now;
    int i = 0;
    foreach (var block in Regex.Split(File.ReadAllText(path), @"(?m)^---\s*$"))
    {
        var text = block.Trim();
        // Заголовок «##### @канал» або «##### @канал|2026-10-24T11:40:00+00:00» (реальний час поста).
        var mh = Regex.Match(text, @"(?m)^#####\s*@([^\s|]+)(?:\|(\S+))?.*$");
        DateTime? at = null;
        if (mh.Success)
        {
            ch = mh.Groups[1].Value; text = text.Replace(mh.Value, "").Trim();
            if (DateTimeOffset.TryParse(mh.Groups[2].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) at = dto.LocalDateTime;
        }
        if (text.Length == 0 || ch is null) continue;
        var si = SourceCatalog.Get(ch);
        if (si is null) { Console.WriteLine($"?? @{ch} нема в каталозі"); continue; }
        var r = demoHub.Process(si, text, at ?? t0.AddSeconds(5 * i));
        i++;
        var line = text.Replace("\n", " ⏎ ");
        if (line.Length > 70) line = line[..70] + "…";
        var what = r.Verdict switch
        {
            HubVerdict.Confirmed => "✅ " + string.Join("; ", r.Confirmed.Select(e => $"{e.Ev.Kind} {e.Place}×{e.Ev.Count} [{string.Join(",", e.Sources)}]")),
            HubVerdict.AllClear => "🟢 відбій " + (r.ClearOblast ?? ""),
            _ => $"{r.Verdict} {r.Note}",
        };
        Console.WriteLine($"@{ch,-18} {line}\n      → {what}");
    }
    Console.WriteLine("\n" + demoHub.Report(20));
}

// Дедуп одинаковых сообщений в коротком окне (репосты/копипаста между каналами).
bool SeenRecently(string text)
{
    var key = Regex.Replace(text.ToLowerInvariant(), @"\s+", " ").Trim();
    if (key.Length < 4) return false;
    var now = DateTime.Now;
    if (seenMsgs.TryGetValue(key, out var t) && now - t < TimeSpan.FromMinutes(3)) return true;
    seenMsgs[key] = now;
    if (seenMsgs.Count > 500) // не растём бесконечно
        foreach (var k in seenMsgs.Where(p => now - p.Value > TimeSpan.FromMinutes(10)).Select(p => p.Key).ToList())
            seenMsgs.Remove(k);
    return false;
}

// Загроза балістики з місцевого каналу — тривога лише як і по областях (BallisticAlert): не прогноз, не новина, не розмова.
static bool KhBallisticAlarm(KhEvent e) =>
    e.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(e.Raw) && BallisticAlert.Classify(e.Raw) == BallisticAlert.Kind.Threat;

// Общая обработка события KharkivMonitor/KyivMonitor: пульс / тихо / тревога+push.
async Task HandleKh(KhEvent e, string src, string time, string zone)
{
    // Під час загрози балістики «Ціль 🚀» / «На Київ» — балістика, а не «крилата».
    e = KyivMonitor.InContext(e, BallisticAlert.AnyIn(zone == "Київ" ? new[] { "Kiev", "Kiev City" } : new[] { "Kharkiv" }, DateTime.Now));
    // 🏙 Міський канал цієї зони (Київ/Харків): короткий пост про подію. Зі звуком — лише
    // нова загроза місту (до події біля міста цілей не було) або загроза балістики.
    var city = CityOf(zone);
    bool hadCity = city is not null && tracker.Active.Any(t => NearBigCity(t) == zone);
    async Task CityPost(TrackUpdate? u)
    {
        if (city?.EventPost(e, u, hadCity, BallisticThreatText, DateTime.Now) is { } p) await city.Post(p.text, null, p.silent);
    }
    if (e.Signal == KhSignal.News)
    {
        Ui.Line(ConsoleColor.DarkGray, $"·  [{time}] {src} — новина/реклама, пропуск"); // пульс
        await CityPost(null); // хіба що «працює ППО»
        return;
    }
    // Прогноз чи новина про балістику («Є попередження про можливий балістичний обстріл Києва цієї/наступної ночі»,
    // «8 балістичних ракет кілька днів тому вдарили по ТЕЦ») — не загроза зараз: без сирени й поста (30.11 20:26,
    // @chyste_neboo: хибна «⚠️ Загроза балістики» в Київ). Той самий фільтр, що й для загрози по областях.
    if (e.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(e.Raw) && !KhBallisticAlarm(e))
    {
        Ui.Line(ConsoleColor.DarkGray, $"·  [{time}] {src} — прогноз/новина про балістику, без тривоги");
        return;
    }
    // «Загроза балістики» — попередження без цілі на карті: ракету ще не запустили.
    if (e.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(e.Raw))
    {
        Ui.Line(ConsoleColor.Red, $"☄ [{time}] {src} · загроза балістики (пуску ще нема)");
        await CityPost(null);
        if (!(lastBallistic is { } lb0 && DateTime.Now - lb0 < TimeSpan.FromMinutes(5)))
        {
            lastBallistic = DateTime.Now;
            await Notify(zone, new AlarmInfo(time, src, BallisticThreatText, e.Raw.Replace("\n", " ").Trim(), ThreatKind.Ballistic, true), clear: false);
        }
        return;
    }
    // «мінус», «-1», «збили» — збито ОДНУ ціль, а не відбій по місту: решта ще летить.
    if (Slang.ShotCount(e.Raw) is { } shotN)
    {
        var hit = tracker.MarkShotZone(zone, shotN, DateTime.Now);
        Ui.Line(ConsoleColor.Green, $"🎯 [{time}] {src} · мінус{(hit is null ? " (цілі на карті нема)" : $" — {ThreatTracker.Label(hit)} · {hit.LastPlace}")}");
        if (hit is not null) MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
        await CityPost(hit is null ? null : new TrackUpdate(hit, false, TrackSound.None, "")); // «🎯 Мінус — Велика Данилівка»
        return;
    }
    var (emoji, label) = KharkivMonitor.Verdict(e);
    var place = e.Places.Count > 0 ? " → " + string.Join(", ", e.Places) : "";
    var kind = e.Kind != ThreatKind.Unknown && e.Signal is KhSignal.Threat or KhSignal.AlarmOn
        ? $" {ThreatParser.Icon(e.Kind)}{(e.Extra != null ? " " + e.Extra : "")}" : "";
    var oneLine = e.Raw.Replace("\n", " ").Trim();

    // Пустая «оголошена тривога» без конкретной цели — НЕ будим (по просьбе юзера),
    // только отметка в консоли. Ждём конкретную угрозу с местом/типом.
    if (e.Signal == KhSignal.AlarmOn)
    {
        Ui.Line(ConsoleColor.Cyan, $"🔔 [{time}] {src} · оголошено тривогу (чекаю конкретну ціль){kind}{place}");
        await CityPost(null); // офіційну тривогу постить RunAlertsLoop; тут — хіба що ППО
        return;
    }

    // ── Живая угроза → трекер: стадии (наближ.→підльот→приліт), ETA, карта ──────
    if (e.Signal == KhSignal.Threat)
    {
        var up = tracker.Ingest(e, zone, DateTime.Now);
        await CityPost(up);
        if (up is { } u)
        {
            lock (u.Threat.Srcs) u.Threat.Srcs.Add(src.TrimStart('@'));
            MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
            // Прилёт → отдельная запись в журнал (для аналитики «прильотів»).
            if (u.StageChanged && u.Threat.Stage == TrackStage.Impact)
                try { File.AppendAllText("alarms.csv", $"{DateTime.Now:yyyy-MM-dd},{DateTime.Now:HH:mm:ss},{zone},{u.Threat.Kind},impact,\"{u.Note.Replace('"', '\'')}\"\n"); } catch { }
            // ПРИЛІТ/НАД ДОМОМ (≤7 км) — окремий найсильніший сигнал і пуш «в укриття».
            bool impactHome = !u.Threat.Recon && u.Threat.DistKm is <= 7
                              && u.Threat.Stage is TrackStage.Impact or TrackStage.Overhead;
            if (impactHome)
            {
                if (OperatingSystem.IsWindows()) SirenSound.PlayImpactHome();
                Ui.Line(ConsoleColor.Red, $"💥 [{time}] {src} · ПРИЛІТ ПОРУЧ · {u.Note}");
                await Notify(zone, new AlarmInfo(time, src, $"💥 ПРИЛІТ ПОРУЧ! Може бути гучно — вибухи/робота ППО. В укриття, від вікон.", oneLine, e.Kind, true, Silent: false), clear: false);
                await MaybeAi(false);
                return;
            }

            // Звук — ТОЛЬКО на реальное событие стадии (новая цель/подлёт/приліт).
            // Раньше пустое None подменялось Ping → пикало на КАЖДЫЙ перепост той же цели
            // («орёт постоянно»). Разведка — молчит совсем.
            bool trackerPlayed = OperatingSystem.IsWindows() && u.Threat.DistKm is not null
                                 && !u.Threat.Recon && u.Sound != TrackSound.None;
            if (trackerPlayed)
                SirenSound.PlayStage(u.Sound, u.Threat.Kind);

            // Будим (пуш), если по твоему району/городу ИЛИ уже на подлёте/над нами/прилёт.
            // Разведку/дорозвідку — НЕ будим (телефон молчит), она только на карте.
            bool wake = !u.Threat.Recon
                     && (e.Tier is KhTier.MyArea or KhTier.CityWide
                        || u.Threat.Stage is TrackStage.Imminent or TrackStage.Overhead or TrackStage.Impact);
            if (u.Threat.Recon)
                Ui.Line(ConsoleColor.DarkGray, $"🛰 [{time}] {src} · {u.Note}  (розвідка — тихо)");
            else if (wake)
                await Notify(zone, new AlarmInfo(time, src, $"{emoji} {u.Note}", oneLine, e.Kind, true, Silent: OperatingSystem.IsWindows() && u.Threat.DistKm is not null), clear: false);
            else // сосед. район/пригород — слышно, поэтому звук есть, но телефон молчит
                Ui.Line(ConsoleColor.Yellow, $"{emoji} [{time}] {src} · {u.Note}  (сусід — тихіше, телефон мовчить)");
        }
        await MaybeAi(false); // настоящий ИИ — совет по обстановке (троттлинг внутри)
        return;
    }

    // ── Отбой/чисто — гасим цели зоны на карте + тихий зелёный пуш ──────────────
    Ui.Line(ConsoleColor.Green, $"{emoji} [{time}] {src} · {label}");
    await CityPost(null);
    if (tracker.Sweep(zone).Count > 0) MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now);
    await Notify(zone, new AlarmInfo(time, src, $"✅ Відбій — {zone} чисто", oneLine, ThreatKind.AllClear, false), clear: true);
}

// ── Тёплый старт: восстановить активную картину из свежих постов каналов ──────
// Тихо (без звука/пуша), с РЕАЛЬНЫМ временем постов — трекер сам погасит устаревшие
// (>4 хв) на первом Tick. Тот же разбор, что и в live/`check`, но при запуске.
async Task WarmStart()
{
    var sources = Enumerable.Empty<(string uname, string kind)>();
    if (WatchKharkiv) sources = sources.Concat(khChannels.Select(u => (uname: u, kind: "kh")));
    if (WatchKyiv) sources = sources.Concat(kyChannels.Select(u => (uname: u, kind: "ky")));
    sources = sources.Concat(uaChannels.Select(u => (uname: u, kind: "ua")));

    foreach (var (uname, kind) in sources)
    {
        Channel? channel = null;
        try
        {
            var resolved = await client.Contacts_ResolveUsername(uname);
            channel = resolved.chats.Values.OfType<Channel>().FirstOrDefault();
        }
        catch { continue; } // канал недоступен — пропускаем, старт не роняем
        if (channel is null) continue;

        Message[] msgs;
        try { msgs = (await client.Messages_GetHistory(channel, limit: 30)).Messages.OfType<Message>().Reverse().ToArray(); }
        catch { continue; }

        foreach (var msg in msgs) // хронологический порядок (старые → новые)
        {
            if (string.IsNullOrWhiteSpace(msg.message)) continue;
            var when = msg.date.ToLocalTime(); // реальное время поста → корректное старение

            if (kind != "ua")
            {
                var e = kind == "kh" ? KharkivMonitor.Analyze(msg.message, MyDistrict) : KyivMonitor.Analyze(msg.message);
                if (e.Signal == KhSignal.News) continue;
                var zone = kind == "kh" ? "Харків" : "Київ";
                if (e.Signal is KhSignal.AlarmOff or KhSignal.Clear) tracker.Sweep(zone);
                else if (!(e.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(e.Raw))) tracker.Ingest(e, zone, when);
            }
            else
            {
                AirFleet.Ingest(msg.message, uname, when); // літаки в повітрі вже кілька годин — не чекаємо наступного поста
                var events = ThreatParser.Parse(msg.message);
                if (events.Any(x => x.Kind == ThreatKind.AllClear)) tracker.SweepUaClear(events);
                tracker.SweepUaOblasts(events);
                foreach (var ev in events)
                    if (!(ev.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(ev.Raw))) tracker.IngestUa(ev, when);
            }
        }
    }

    // Приватні UA-канали (без @username, напр. закрита Розвідка неба) — резолвимо по ID.
    if (privateUaIds.Count > 0)
    {
        try
        {
            var dialogs = await client.Messages_GetAllDialogs();
            foreach (var channel in dialogs.chats.Values.OfType<Channel>().Where(c => privateUaIds.Contains(c.ID)))
            {
                Message[] msgs;
                try { msgs = (await client.Messages_GetHistory(channel, limit: 30)).Messages.OfType<Message>().Reverse().ToArray(); }
                catch { continue; }
                foreach (var msg in msgs)
                {
                    if (string.IsNullOrWhiteSpace(msg.message)) continue;
                    var when = msg.date.ToLocalTime();
                    var events = ThreatParser.Parse(msg.message);
                    if (events.Any(x => x.Kind == ThreatKind.AllClear)) tracker.SweepUaClear(events);
                    tracker.SweepUaOblasts(events);
                    foreach (var ev in events) tracker.IngestUa(ev, when);
                }
            }
        }
        catch { /* приватні недоступні — старт не роняем */ }
    }

    // 🌙 Прогнози на ніч від усіх моніторів — із власного журналу (після оновлення сервера ввечері
    // картка «Що вночі» інакше лишалась би з одним каналом).
    try
    {
        var evn = EveningOutlook.EveningOf(DateTime.Now);
        foreach (var day in new[] { evn, evn.AddDays(1) }.Where(d => d <= DateTime.Today))
        {
            var jf = Path.Combine("journal", $"{day:yyyy-MM-dd}.jsonl");
            if (!File.Exists(jf)) continue;
            foreach (var line in File.ReadLines(jf))
            {
                if (!line.Contains("\"kind\":\"post\"")) continue;
                using var jd = System.Text.Json.JsonDocument.Parse(line);
                var jr = jd.RootElement;
                var when = day + TimeSpan.Parse(jr.GetProperty("t").GetString()!);
                if (when < evn.AddHours(17) || when > DateTime.Now) continue;
                var jch = jr.GetProperty("ch").GetString() ?? "";
                bool trusted = SourceCatalog.Get(jch) is not null || khChannels.Contains(jch) || kyChannels.Contains(jch)
                    || uaChannels.Contains(jch) || launchChannels.Contains(jch);
                if (!trusted || cityChannels.Any(c => string.Equals(c.Handle.TrimStart('@'), jch, StringComparison.OrdinalIgnoreCase))) continue;
                EveningOutlook.Feed(jch, jr.GetProperty("text").GetString() ?? "", when);
            }
        }
        if (EveningOutlook.Has(evn)) MapWriter.OutlookJson = EveningOutlook.Json(null);
    }
    catch (Exception ex) { Console.Error.WriteLine("⚠ outlook з журналу: " + ex.Message); }

    // 🚀 Канали пусків: відновити останню хвилю й оцінку «у повітрі» (без пушів).
    foreach (var lu in launchChannels)
    {
        try
        {
            var res = await client.Contacts_ResolveUsername(lu);
            if (res.chats.Values.OfType<Channel>().FirstOrDefault() is not { } lch) continue;
            var hist = (await client.Messages_GetHistory(lch, limit: 40)).Messages.OfType<Message>().Reverse();
            foreach (var msg in hist)
            {
                if (string.IsNullOrWhiteSpace(msg.message)) continue;
                var when = msg.date.ToLocalTime();
                // Вечірня оцінка цього вечора — і після перезапуску (інакше пост «що вночі» губився).
                if (EveningOutlook.EveningOf(when) == EveningOutlook.EveningOf(DateTime.Now) && EveningOutlook.Ingest(msg.message, when)) continue;
                if (LaunchFeed.ParseLaunch(msg.message) is { } b0 && when > DateTime.Now.AddHours(-14)) lock (launchLog) launchLog.Add((when, b0));
                if (DateTime.Now - when > TimeSpan.FromHours(3)) continue; // старе — не цікаво
                if (LaunchFeed.ParseLaunch(msg.message) is { } b) { lastBatch = b; lastBatchAt = when; }
                else if (LaunchFeed.ParseAirborne(msg.message) is int a) { airReported = a; airReportedAt = when; }
            }
        }
        catch { /* канал недоступний — старт не роняем */ }
    }
    PublishAir();

    tracker.Tick(DateTime.Now);                                  // погасить устаревшее по реальному времени
    MapWriter.Write(MapPath, tracker, MyDistrict, DateTime.Now); // нарисовать актуальную картину
    var live = tracker.Active.Count;
    Ui.Line(live > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray,
        live > 0 ? $"🗺  Тёплий старт: відновлено активних цілей — {live}"
                 : "🗺  Тёплий старт: зараз чисто (свіжих загроз немає)");
    await MaybeAi(false); // ИИ-совет по восстановленной обстановке (троттлинг/только близкие — внутри)
}

// ── конфиг/секреты ───────────────────────────────────────────────────────────
string? Config(string what) => what switch
{
    // Сервер (Linux) і запуски на ПК — РІЗНІ сесії. Один ключ з двох IP Telegram відкликає на обох
    // (AUTH_KEY_DUPLICATED, 30.10: сервер лежав, поки не увійшли заново). Окрема сесія ПК просить код раз.
    "session_pathname"  => OperatingSystem.IsWindows() ? (Directory.Exists("src/Reader") ? "src/Reader/" : "") + "WTelegram.local.session" : "WTelegram.session", // на сервері завжди /data: архів ночей створює там src/Reader
    "api_id"            => Secret("api_id"),
    "api_hash"          => Secret("api_hash"),
    "phone_number"      => Secret("phone_number"),
    "user_id"           => OperatingSystem.IsWindows() ? null : "-1", // сервер: акаунт — той, що в сесії (вхід по QR)
    "verification_code" => AskOrFile("Код подтверждения из Telegram: ", "telegram_code.txt"),
    "password"          => AskOrFile("Пароль 2FA (Enter, если нет): ", "telegram_password.txt"),
    _                   => null
};

// Загружает secrets.local.txt в словарь (без запроса в консоли). Идемпотентно.
void LoadSecrets()
{
    if (secrets is not null) return;
    secrets = new(StringComparer.OrdinalIgnoreCase);
    var path = File.Exists("secrets.local.txt") ? "secrets.local.txt"
             : File.Exists("src/Reader/secrets.local.txt") ? "src/Reader/secrets.local.txt" : "secrets.local.txt";
    if (File.Exists(path))
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq > 0) secrets[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
}

// Читает secrets.local.txt (key=value). Если ключа нет — спросит в консоли.
string? Secret(string key)
{
    LoadSecrets();
    return secrets!.TryGetValue(key, out var v) && v.Length > 0 ? v : Ask($"Введите {key}: ");
}

static string? Ask(string prompt)
{
    Console.Write(prompt);
    return Console.ReadLine();
}

// На сервері (Docker у фоні) консолі немає: тоді чекаємо, поки відповідь покладуть у файл
// (/data/telegram_code.txt), напр. з SSH:  echo 12345 | sudo tee /opt/waralarm/data/telegram_code.txt
// Так вхід не залежить від того, чи живе SSH-сесія, і контейнер не падає в цикл «новий код».
static string? AskOrFile(string prompt, string file)
{
    Console.Write(prompt);
    if (!Console.IsInputRedirected) return Console.ReadLine();
    var line = Console.ReadLine();
    if (!string.IsNullOrWhiteSpace(line)) return line.Trim();
    Console.WriteLine($"\n⌛ Немає консолі — чекаю відповідь у файлі {Path.GetFullPath(file)} (до 30 хв) …");
    var deadline = DateTime.UtcNow.AddMinutes(30);
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            if (File.Exists(file))
            {
                var v = File.ReadAllText(file).Trim();
                File.Delete(file);
                if (v.Length > 0) { Console.WriteLine($"📨 Відповідь з {file} отримано."); return v; }
            }
        }
        catch (IOException) { }
        Thread.Sleep(2000);
    }
    return null;
}

// Читает settings.local.txt (key=value) в словарь. Нет файла — пустой словарь (дефолты).
Dictionary<string, string> LoadConfig(string path)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (File.Exists(path))
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq > 0) d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
    return d;
}

// ── Демонстрация парсера на реальных постах (оффлайн) ─────────────────────────
void RunParseDemo(string path)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не найден файл: {path}"); return; }

    var posts = Regex.Split(File.ReadAllText(path), @"(?m)^=====.*$")
        .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

    const string myOblast = "Харківська", myCity = "Харків";
    Console.WriteLine($"👤 Тестовая локация: {myCity} ({myOblast})\n");

    int alarms = 0;
    for (int i = 0; i < posts.Count; i++)
    {
        var evs = ThreatParser.Parse(posts[i]);
        Console.WriteLine($"── пост #{i + 1} " + new string('─', 34));
        if (evs.Count == 0) { Console.WriteLine("   · шум/новость — угроз нет\n"); continue; }

        foreach (var e in evs)
        {
            var rel = ThreatParser.Relevance(e, myOblast, myCity);
            if (rel != RelLevel.None) alarms++;
            string tag = rel switch
            {
                RelLevel.City   => "   ← 🔴 ТРИВОГА (твоє місто)",
                RelLevel.Oblast => "   ← 🟠 твоя область",
                _               => ""
            };
            var s = $"   {ThreatParser.Icon(e.Kind)} {e.Kind,-9}";
            if (e.Count > 1)     s += $" ×{e.Count}";
            if (e.Oblast != null) s += $" | обл: {e.Oblast}";
            if (e.City != null)   s += $" | ціль: {e.City}";
            if (e.Extra != null)  s += $" | {e.Extra}";
            Console.WriteLine(s + tag);
        }
        Console.WriteLine();
    }
    Console.WriteLine($"Σ постов: {posts.Count} · сигналов релевантных тебе: {alarms}");
}

// ── Демонстрация харьковского монитора на реальных постах (оффлайн) ───────────
void RunKharkivDemo(string path, string myDistrict)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не найден файл: {path}"); return; }

    // Блоки постов разделены строкой из «-----», первая строка блока — @канал.
    var blocks = Regex.Split(File.ReadAllText(path).Replace("\r", ""), @"(?m)^-----\s*$")
        .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();

    Console.WriteLine($"👤 Твій район: {myDistrict}");
    Console.WriteLine("   🔴 буди · 🟠 весь город · 🟡 сосед. район · 🟢 пригород · ▫️ область · · шум\n");

    int alarm = 0, pre = 0;
    foreach (var block in blocks)
    {
        string channel = "@?", body = block;
        var nl = block.IndexOf('\n');
        if (block.StartsWith("@")) { channel = nl > 0 ? block[..nl].Trim() : block; body = nl > 0 ? block[(nl + 1)..].Trim() : ""; }

        var e = KharkivMonitor.Analyze(body, myDistrict);
        var (emoji, label) = KharkivMonitor.Verdict(e);
        if (e.Alarm) alarm++; else if (e.PreAlert) pre++;

        var oneLine = body.Replace("\n", " ⏎ ");
        if (oneLine.Length > 64) oneLine = oneLine[..61] + "…";

        var extra = "";
        if (e.Kind != ThreatKind.Unknown && e.Signal is KhSignal.Threat or KhSignal.AlarmOn)
            extra += $" {ThreatParser.Icon(e.Kind)}{(e.Extra != null ? " " + e.Extra : "")}";
        if (e.Places.Count > 0) extra += $" → {string.Join(", ", e.Places)}";

        Console.WriteLine($"{emoji} {channel,-16} {oneLine}");
        Console.WriteLine($"     {label}{extra}");
    }
    Console.WriteLine($"\nΣ постов: {blocks.Count} · 🔴/🟠 разбудили: {alarm} · 🟡/🟢 предупредили: {pre}");
}

// ── Симуляция живой тревоги со звуком (тот же путь, что и в LISTEN) ───────────
void RunKharkivSim(string myDistrict, string path)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не найден файл: {path}"); return; }
    var blocks = Regex.Split(File.ReadAllText(path).Replace("\r", ""), @"(?m)^-----\s*$")
        .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();

    Console.WriteLine($"🎧 Симуляція живої тривоги · район: {myDistrict}");
    Console.WriteLine("   (звук лунає на 🔴/🟠 — точно як у бойовому режимі)");
    Console.WriteLine($"🗺  Карта малюється з новин у реальному часі: {Path.GetFullPath(MapPath)}");
    Console.WriteLine("    (відкрий у браузері — вона оновлюється сама)\n");
    MapWriter.Write(MapPath, tracker, myDistrict, DateTime.Now);

    foreach (var block in blocks)
    {
        string channel = "@?", body = block;
        var nl = block.IndexOf('\n');
        if (block.StartsWith("@")) { channel = nl > 0 ? block[..nl].Trim() : block; body = nl > 0 ? block[(nl + 1)..].Trim() : ""; }

        var e = KharkivMonitor.Analyze(body, myDistrict);
        if (e.Signal == KhSignal.News) continue;
        var (emoji, label) = KharkivMonitor.Verdict(e);
        var place = e.Places.Count > 0 ? " → " + string.Join(", ", e.Places) : "";

        // Рисуем по новостям: каждый пост → в трекер → перерисовка карты (как в live).
        var up = tracker.Ingest(e, "Харків", DateTime.Now);
        if (e.Signal is KhSignal.AlarmOff or KhSignal.Clear) tracker.Sweep("Харків");
        MapWriter.Write(MapPath, tracker, myDistrict, DateTime.Now);

        if (up is { } u && u.Threat.DistKm is not null)
            Console.WriteLine($"{emoji}🔊 {channel,-15} {u.Note}");
        else
            Console.WriteLine($"{(e.Alarm ? emoji + "🔊" : emoji)} {channel,-15} {label}{place}");

        if (up is { } u2 && u2.Threat.DistKm is not null && OperatingSystem.IsWindows())
        { SirenSound.PlayStage(u2.Sound == TrackSound.None ? TrackSound.Ping : u2.Sound, u2.Threat.Kind); Thread.Sleep(3200); }
        else if (e.Alarm) { SirenNotifier.Play(e.Kind, e.Tier == KhTier.MyArea, false); Thread.Sleep(3200); }
        else Thread.Sleep(400);
    }
    Console.WriteLine($"\n✅ Симуляція завершена. Карта: {Path.GetFullPath(MapPath)}");
    Console.WriteLine("   Так само вона малюється наживо (dotnet run) і в `check` по свіжих постах.");
}

// ── 🏙 Сухий прогон міського каналу:  dotnet run -- citysim kyiv|kharkiv ─────
// Ті самі кроки, що наживо (HandleKh → EventPost, дошка BuildCityRaidPost, AlertStep),
// але нічого не надсилає — друкує, що пішло б у канал.
async Task RunCitySim(CityChannel.City info, string path)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не знайдено файл: {path}"); return; }
    var blocks = Regex.Split(File.ReadAllText(path).Replace("\r", ""), @"(?m)^-----\s*$")
        .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
    var cc = new CityChannel(info, "(сухий прогон)", null);
    Console.WriteLine($"🏙 citysim {info.Name}: {blocks.Count} постів з {path}. Нічого не надсилається.\n");

    // 1) Офіційна тривога: поточний стан API + приклад постів тривоги/відбою.
    var snap = await OfficialAlerts.FetchFull();
    var lvl = snap.Ok ? snap.LevelAt(info.Lat, info.Lon) : null;
    Console.WriteLine($"🛰 API тривог: {(snap.Ok ? $"зараз у точці центру ({OblastGeo.PolyName(info.Lat, info.Lon)}) — {lvl ?? "без тривоги"}" : "не відповів (це не відбій)")}\n");
    var t0 = DateTime.Now;
    cc.AlertStep(null, t0);                              // перший знімок — без поста
    foreach (var (lv, min) in new[] { ("red", 1), ("red", 2), (null as string, 3), ("red", 4), (null, 30), (null, 31) })
        if (cc.AlertStep(lv, t0.AddMinutes(min)) is { } ap) await cc.Post(ap);
    Console.WriteLine("   (вище: тривога; один «пропуск» на 3-й хв — не відбій; відбій — після двох опитувань без тривоги)\n");

    // 2) Пости моніторів → цілі; зведення за тим самим розкладом, що наживо (раз на 8 хв).
    //    Блок «@ua» — пост всеукраїнського каналу (ThreatParser): цілі по областях зони.
    //    Кожне зведення — ще й карта зони у файл citysim_<key>_N.jpg (нічого не надсилається).
    var zone = info.Name;
    int posts = 0, digests = 0;
    var now = DateTime.Now;
    string lastText = "";
    async Task Digest(DateTime at)
    {
        var all = tracker.Active.Where(t => t.Pos is not null).ToList();
        var core = cc.DigestCore(all.Where(cc.InScope).ToList(), all);
        switch (cc.DigestStep(core, at))
        {
            case CityChannel.DigestAction.Post:
                var text = cc.DigestText(core, snap.Ok ? snap.ByOblastWhole : null, snap.Ok ? snap.ByPolygon : null, at);
                var map = await BuildCityMap(cc);
                var file = $"citysim_{info.Key}_{++digests}.jpg";
                if (map is not null) await File.WriteAllBytesAsync(file, map);
                Console.WriteLine($"🕒 {at:HH:mm:ss} зведення #{digests}{(cc.DigestLoud ? " 🔔" : " 🔕")} · карта → {file} ({(map?.Length ?? 0) / 1024} КБ)");
                await cc.Post(text, map, silent: !cc.DigestLoud);
                cc.DigestSent(core, null, at);
                lastText = text;
                break;
            case CityChannel.DigestAction.Close:
                Console.WriteLine($"✏ {at:HH:mm:ss} редагування останнього зведення:\n{CityChannel.Plain(cc.ClosedText(lastText, at))}\n");
                break;
        }
    }
    foreach (var block in blocks)
    {
        string channel = "@?", body = block;
        var nl = block.IndexOf('\n');
        if (block.StartsWith("@")) { channel = nl > 0 ? block[..nl].Trim() : block; body = nl > 0 ? block[(nl + 1)..].Trim() : ""; }
        now = now.AddSeconds(40);
        var one = body.Replace("\n", " ⏎ ");
        Console.WriteLine($"⇢ {now:HH:mm:ss} {channel} · {(one.Length > 70 ? one[..67] + "…" : one)}");
        if (channel.Equals("@ua", StringComparison.OrdinalIgnoreCase))
            foreach (var ev in ThreatParser.Parse(body)) tracker.IngestUa(ev, now);
        else
        {
            var e = info.Key == "kyiv" ? KyivMonitor.Analyze(body) : KharkivMonitor.Analyze(body, MyDistrict);
            bool hadCity = tracker.Active.Any(t => NearBigCity(t) == zone);
            TrackUpdate? th = null;
            // Той самий порядок гілок, що в HandleKh.
            if (e.Signal == KhSignal.News || (e.Kind == ThreatKind.Ballistic && Slang.BallisticThreat(e.Raw)) || e.Signal == KhSignal.AlarmOn) { }
            else if (Slang.ShotCount(e.Raw) is { } shotN) tracker.MarkShotZone(zone, shotN, now);
            else if (e.Signal == KhSignal.Threat) th = tracker.Ingest(e, zone, now);
            else tracker.Sweep(zone);
            if (cc.EventPost(e, th, hadCity, BallisticThreatText, now) is { } p) { posts++; await cc.Post(p.text, null, p.silent); }
        }
        await Digest(now);
    }
    // Хвіст: ще 20 хв після останнього поста (кроки по 30 с, як наживо) — наступні зведення й закриття.
    for (int k = 0; k < 40; k++) { now = now.AddSeconds(30); tracker.Sweep(zone); await Digest(now); }
    Console.WriteLine($"Σ постів моніторів: {blocks.Count} → зведень: {digests} · миттєвих (балістика): {posts}");
}

// ── Демонстрация киевского монитора (оффлайн, гость в Киеве) ──────────────────
void RunKyivDemo(string path)
{
    if (!File.Exists(path)) { Console.WriteLine($"❌ Не найден файл: {path}"); return; }
    var blocks = Regex.Split(File.ReadAllText(path).Replace("\r", ""), @"(?m)^-----\s*$")
        .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();

    Console.WriteLine("🏙 Киев · гость (тревога по всему городу)");
    Console.WriteLine("   🟠 буди (весь Киев) · 🟢 пригород · ▫️ область/транзит · ✅ отбой · · шум\n");

    int alarm = 0, pre = 0;
    foreach (var block in blocks)
    {
        string channel = "@?", body = block;
        var nl = block.IndexOf('\n');
        if (block.StartsWith("@")) { channel = nl > 0 ? block[..nl].Trim() : block; body = nl > 0 ? block[(nl + 1)..].Trim() : ""; }

        var e = KyivMonitor.Analyze(body);
        var (emoji, label) = KharkivMonitor.Verdict(e);
        if (e.Alarm) alarm++; else if (e.PreAlert) pre++;
        var place = e.Places.Count > 0 ? " → " + string.Join(", ", e.Places) : "";
        var kind = e.Kind != ThreatKind.Unknown && e.Signal is KhSignal.Threat
            ? $" {ThreatParser.Icon(e.Kind)}{(e.Extra != null ? " " + e.Extra : "")}" : "";
        Console.WriteLine($"{(e.Alarm ? emoji + "🔊" : emoji)} {channel,-14} {label}{kind}{place}");
    }
    Console.WriteLine($"\nΣ постов: {blocks.Count} · 🟠 разбудили: {alarm} · 🟢 предупредили: {pre}");
}

// ── Статистика по журналу тревог alarms.csv ──────────────────────────────────
void RunStats(string path)
{
    if (!File.Exists(path)) { Console.WriteLine("📊 Ещё нет данных: alarms.csv появится после первых тревог."); return; }

    var rows = File.ReadAllLines(path)
        .Select(l => l.Split(',')).Where(c => c.Length >= 5).ToList();
    if (rows.Count == 0) { Console.WriteLine("📊 Журнал пуст."); return; }

    int alarms = rows.Count(c => c[4] != "clear");
    int clears = rows.Count(c => c[4] == "clear");
    Console.WriteLine($"📊 Статистика тревог  ·  всего записей: {rows.Count}");
    Console.WriteLine($"   🔴 тревог: {alarms} · ✅ отбоев: {clears}\n");

    Console.WriteLine("По городам:");
    foreach (var g in rows.Where(c => c[4] != "clear").GroupBy(c => c[2]).OrderByDescending(g => g.Count()))
        Console.WriteLine($"   {g.Key,-10} {g.Count()}");

    Console.WriteLine("\nПо типам угроз:");
    foreach (var g in rows.Where(c => c[4] != "clear").GroupBy(c => c[3]).OrderByDescending(g => g.Count()))
        Console.WriteLine($"   {g.Key,-12} {g.Count()}");

    Console.WriteLine("\nПо дням (последние 7):");
    foreach (var g in rows.Where(c => c[4] != "clear").GroupBy(c => c[0]).OrderByDescending(g => g.Key).Take(7))
        Console.WriteLine($"   {g.Key}  {new string('█', Math.Min(40, g.Count()))} {g.Count()}");

    var lastRow = rows[^1];
    Console.WriteLine($"\nПоследняя запись: {lastRow[0]} {lastRow[1]} · {lastRow[2]} · {(lastRow.Length >= 6 ? lastRow[5].Trim('"') : lastRow[4])}");
}
