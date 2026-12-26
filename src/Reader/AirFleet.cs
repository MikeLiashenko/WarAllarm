using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// ── WarAlarm · Літаки-носії (стратегічна авіація) ────────────────────────────
// Канали пишуть про Ту-22М3 / Ту-95МС / Ту-160 задовго до пусків: «зліт 3х Ту-22М3 з ае. Оленья»,
// «3 Ту-22м3 над Орловською областю», «курсом на пускові рубежі (Брянська/Орловська)»,
// «1 борт південніше Орла», «повертаються на аеродром Українка». Тут — групи бортів:
// тип, кількість, звідки, де зараз, куди летять, фаза (у повітрі → на рубежах → пуски →
// повертаються → сіли). Між постами група летить до мети зі своєю швидкістю.
// Тактична авіація над морями / окупованим півднем («Су-34 над Азовським морем», «від ТОТ
// Бердянськ в напрямку Приморськ») — теж тут; над прикордонням РФ її веде AviationFeed (зони КАБ).

public static class AirFleet
{
    public enum Phase { Up, Lines, Launched, Return, Landed, Transfer }
    enum PlaceKind { Airfield, Region, Sea }

    public sealed class Group
    {
        public int Id;
        public string Type = "";
        public bool Strategic;
        public int N;
        public Phase Phase;
        public string Origin = "";
        public (double lat, double lon)? OriginPos;
        public (double lat, double lon)? Pos;    // де бачили востаннє (на момент PosAt)
        public DateTime PosAt;
        public string Where = "";
        public (double lat, double lon)? Dest;   // куди летять
        public string DestName = "";
        public double? Heading;                  // справжній курс (дві точки), якщо мети нема
        public bool Circling;
        public bool More;                        // створена постом «ще N бортів»
        public bool AutoReturn;                  // «повертаються» поставили самі (давно пуски), а не канал
        public DateTime First, Seen, PhaseAt;
        public string Eta = "";
        public readonly Dictionary<string, int> Votes = new(StringComparer.OrdinalIgnoreCase); // останнє число бортів від кожного каналу
        public readonly HashSet<string> Srcs = new(StringComparer.OrdinalIgnoreCase);
        public double Kmh;

        /// Де група зараз: від останньої точки летить до мети зі своєю швидкістю (не далі мети).
        public (double lat, double lon)? PosAt_(DateTime now)
        {
            if (Pos is not { } p) return null;
            if (Dest is not { } d || Kmh <= 0 || Phase is Phase.Landed or Phase.Lines or Phase.Launched) return p;
            double total = ThreatGeo.Km(p, d), go = Kmh * Math.Max(0, (now - PosAt).TotalHours);
            if (total < 1 || go >= total) return d;
            double f = go / total;
            return (p.lat + (d.lat - p.lat) * f, p.lon + (d.lon - p.lon) * f);
        }

        public double? HeadingNow => Pos is { } p && Dest is { } d && ThreatGeo.Km(p, d) > 5 ? ThreatGeo.Bearing(p, d) : Heading;
    }

    static readonly List<Group> _groups = new();
    static int _nextId;
    static readonly object _gate = new();
    public static IReadOnlyList<Group> Active { get { lock (_gate) return _groups.ToList(); } }
    public static void Reset() { lock (_gate) { _groups.Clear(); _loneLaunch.Clear(); _nextId = 0; } }

    // ── типи ──
    static readonly Regex StratRe = new(@"(?<![\p{L}\d])ту\s*-?\s*(?<m>22|95|160)(?:\s*-?\s*м\s*3|\s*мс|\s*м)?(?![\d])", RegexOptions.IgnoreCase);
    static readonly Regex TacRe = new(@"(?<![\p{L}\d])(?<t>су|міг|миг)\s*-?\s*(?<m>24|25|27|29|30|34|35|57)(?![\d])|(?<s>сушк\w*|сушки|петух\w*)", RegexOptions.IgnoreCase);
    static string StratName(string m) => m switch { "22" => "Ту-22М3", "95" => "Ту-95МС", _ => "Ту-160" };
    static double Speed(string type) => type switch { "Ту-22М3" => 820, "Ту-95МС" => 700, "Ту-160" => 850, _ => 750 };

    // ── місця (РФ, моря, окупований південь, аеродроми базування) ──
    // name — як писати в «де» (називний), re — основа слова в будь-якому відмінку (укр/рос).
    static readonly (string re, string name, double lat, double lon, PlaceKind kind)[] Places =
    {
        // аеродроми
        (@"оленья|оленьей|оленьї|оленій|оленегорськ\w*|оленегорск\w*", "Оленья", 68.15, 33.46, PlaceKind.Airfield),
        (@"енгельс\w*|энгельс\w*", "Енгельс", 51.48, 46.21, PlaceKind.Airfield),
        (@"українк\w*|украинк\w*|далекого сходу|далекий схід|дальнего востока", "Українка", 51.17, 128.45, PlaceKind.Airfield),
        (@"(?<=(?:аеродром\w*|ае\.?|аер\.?|аэродром\w*)\s*[«""„]?)(?:біла|білої|белая|белой)", "Біла", 52.92, 103.57, PlaceKind.Airfield),
        (@"шайковк\w*", "Шайковка", 54.23, 34.37, PlaceKind.Airfield),
        (@"моздок\w*", "Моздок", 43.79, 44.60, PlaceKind.Airfield),
        (@"саваслейк\w*", "Саваслейка", 55.85, 42.31, PlaceKind.Airfield),
        (@"сольц\w*", "Сольці", 58.14, 30.33, PlaceKind.Airfield),
        (@"хотилов\w*", "Хотилово", 57.66, 34.10, PlaceKind.Airfield),
        (@"морозовськ\w*|морозовск\w*", "Морозовськ", 48.31, 41.79, PlaceKind.Airfield),
        (@"єйськ\w*|ейск\w*", "Єйськ", 46.68, 38.21, PlaceKind.Airfield),
        (@"бельбек\w*", "Бельбек", 44.69, 33.57, PlaceKind.Airfield),
        // області / республіки РФ
        (@"мурманськ\w*|мурманск\w*", "Мурманська обл.", 68.0, 33.5, PlaceKind.Region),
        (@"карелі\w*|карели\w*", "Карелія", 63.5, 33.0, PlaceKind.Region),
        (@"(?:республі\w+|республи\w+)\s+комі|(?<![\p{L}])комі(?![\p{L}])", "Комі", 63.5, 54.0, PlaceKind.Region),
        (@"вологод\w*|вологд\w*", "Вологодська обл.", 59.5, 40.0, PlaceKind.Region),
        (@"ленінградськ\w*|ленинградск\w*", "Ленінградська обл.", 59.6, 31.5, PlaceKind.Region),
        (@"новгородськ\w*|новгородск\w*", "Новгородська обл.", 58.4, 32.5, PlaceKind.Region),
        (@"псковськ\w*|псковск\w*", "Псковська обл.", 57.5, 29.5, PlaceKind.Region),
        (@"тверськ\w*|тверск\w*|твер[іи](?![\p{L}])", "Тверська обл.", 57.0, 34.9, PlaceKind.Region),
        (@"смоленськ\w*|смоленск\w*", "Смоленська обл.", 54.8, 32.9, PlaceKind.Region),
        (@"брянськ\w*|брянск\w*|брянщин\w*", "Брянська обл.", 52.9, 33.6, PlaceKind.Region),
        (@"орловськ\w*|орловск\w*|орл[аеуі](?![\p{L}])|орел(?![\p{L}])|орёл", "Орловська обл.", 52.85, 36.2, PlaceKind.Region),
        (@"курськ\w*|курск\w*|курщин\w*", "Курська обл.", 51.7, 36.3, PlaceKind.Region),
        (@"бєлгород\w*|белгород\w*|бнр(?![\p{L}])", "Бєлгородська обл.", 50.75, 37.0, PlaceKind.Region),
        (@"воронез\w*|воронеж\w*", "Воронезька обл.", 51.0, 39.8, PlaceKind.Region),
        (@"калузьк\w*|калужск\w*|калуг\w*", "Калузька обл.", 54.4, 35.4, PlaceKind.Region),
        (@"тульськ\w*|тульск\w*", "Тульська обл.", 53.9, 37.6, PlaceKind.Region),
        (@"московськ\w*|московск\w*|подмосков\w*|москв\w*", "Московська обл.", 55.7, 37.6, PlaceKind.Region),
        (@"липецьк\w*|липецк\w*", "Липецька обл.", 52.6, 39.4, PlaceKind.Region),
        (@"рязан\w*", "Рязанська обл.", 54.4, 40.6, PlaceKind.Region),
        (@"тамбов\w*", "Тамбовська обл.", 52.7, 41.5, PlaceKind.Region),
        (@"ярослав\w*", "Ярославська обл.", 57.8, 39.4, PlaceKind.Region),
        (@"нижньогородськ\w*|нижегородск\w*", "Нижньогородська обл.", 56.3, 44.0, PlaceKind.Region),
        (@"саратов\w*", "Саратовська обл.", 51.6, 46.0, PlaceKind.Region),
        (@"самарськ\w*|самарск\w*|самар[аиі](?![\p{L}])", "Самарська обл.", 53.2, 50.1, PlaceKind.Region),
        (@"ульяновськ\w*|ульяновск\w*", "Ульяновська обл.", 54.3, 48.4, PlaceKind.Region),
        (@"пензенськ\w*|пензенск\w*|пенз[аиі](?![\p{L}])", "Пензенська обл.", 53.2, 44.5, PlaceKind.Region),
        (@"татарстан\w*", "Татарстан", 55.5, 50.5, PlaceKind.Region),
        (@"оренбур\w*", "Оренбурзька обл.", 51.8, 55.1, PlaceKind.Region),
        (@"тюмен\w*", "Тюменська обл.", 57.15, 65.5, PlaceKind.Region),
        (@"волгоград\w*", "Волгоградська обл.", 49.5, 44.5, PlaceKind.Region),
        (@"астрахан\w*", "Астраханська обл.", 46.8, 47.5, PlaceKind.Region),
        (@"ростовськ\w*|ростовск\w*|ростов\w*", "Ростовська обл.", 47.7, 40.7, PlaceKind.Region),
        (@"краснодар\w*|кубан\w*", "Краснодарський край", 45.3, 39.0, PlaceKind.Region),
        // моря / окупований південь
        (@"каспі\w*|каспи\w*", "Каспійське море", 44.8, 48.5, PlaceKind.Sea),
        (@"азовськ\w*|азовск\w*", "Азовське море", 46.0, 36.6, PlaceKind.Sea),
        (@"чорн\w+\s+мор\w*|черн\w+\s+мор\w*", "Чорне море", 43.9, 33.5, PlaceKind.Sea),
        (@"баренцев\w*", "Баренцеве море", 70.5, 38.0, PlaceKind.Sea),
        (@"крим\w*|крым\w*", "Крим", 45.3, 34.4, PlaceKind.Sea),
        (@"бердянськ\w*|бердянск\w*", "Бердянськ", 46.76, 36.79, PlaceKind.Sea),
        (@"приморськ\w*|приморск\w*", "Приморськ", 46.73, 36.35, PlaceKind.Sea),
        (@"маріупол\w*|мариупол\w*", "Маріуполь", 47.10, 37.55, PlaceKind.Sea),
        (@"таганрог\w*", "Таганрог", 47.22, 38.90, PlaceKind.Sea),
    };
    static readonly Regex[] PlaceRes = Places.Select(p => new Regex(@"(?<![\p{L}])(?:" + p.re + ")", RegexOptions.IgnoreCase)).ToArray();

    // Пускові рубежі Ту-22М3, коли канал не назвав де: межа Брянської та Орловської (12.12, 10.12).
    static readonly (double lat, double lon) Kh22Lines = (52.9, 35.0);

    // Контекст перед назвою місця — звідки / куди / де.
    static readonly Regex OriginBefore = new(@"(?:^|[\s(,])(?:з|із|зі|с|від|от|из)\s+(?:(?:аеродрому|аэродрома|авіабази|авиабазы|ае|аер|аб|тот)\.?\s*)?[«""„]?\s*$", RegexOptions.IgnoreCase);
    static readonly Regex DestBefore = new(@"курс\w*|напрямк\w*|направлен\w*|в бік|у бік|переліт\w*|передислок\w*|перебаз\w*|повертаю\w*|повертаєт\w*|возвращ\w*|летять|летить|летят|летит|прямує|прямують|рубеж\w*|рубіж\w*|очікуємо|ожидаем|на аеродром|до аеродрому|в сторону|у сторону", RegexOptions.IgnoreCase);
    static readonly Regex StrongPosBefore = new(@"(?:^|[\s(])(?:над|в межах|у межах|в пределах|в районі|у районі|в районе|біля|южнее|севернее|западнее|восточнее|південніше|північніше|західніше|східніше|на межі|на границе|підлітають до|підлітає до|подлетают к|залітають|залітає|залетают|заходят|заходять|увійшли|увійшов|вошли|перебува\w*|находятся|кола|круги|над акваторі\w*|в акваторі\w*|у акваторі\w*)(?:\s+\S+){0,4}\s*$", RegexOptions.IgnoreCase);

    // Новини / огляди, а не політ.
    static readonly Regex NewsRe = new(@"(?:може|можуть|может|могут)\s+(?:застосувати|запустити|применить)|жодної інформації|інформації\s+(?:\S+\s+){0,4}нема|не маю|не фіксуємо|не відмічаємо|без інформації|знищ|уражен|ураж|атак\w*\s+на\s+аеродром|знімк|супутник|fire point|оцінка діяльності|в готовності|сумарний залп|генеральн\w+ штаб|генштаб|вибух\w*\s+на\s+аеродром|збит\w*\s+(?:су|ту|міг)|втрат|минул\w+ доб|за добу|(?<!\p{L})впал[иа]?(?!\p{L})|не\s+долетів|які\s+(?:вранці|вночі|вчора|зранку)|можлив\p{L}*\s+(?:\p{L}+\s+)?(?:виліт|вилет)|готу\p{L}*\s+(?:\p{L}+\s+)?(?:масштабн|масован|комбінован)\p{L}*\s+(?:\p{L}+\s+)?удар|можуть\s+залучити", RegexOptions.IgnoreCase);
    static readonly Dictionary<string, (string src, DateTime at)> _loneLaunch = new();
    static readonly Regex ActiveRe = new(@"зліт|злет|виліт|вилет|в повітрі|у повітрі|в воздухе|летять|летить|летят|курс|підлітають|підлітає|залітають|над\s|в межах|у межах|в районі|у районі|повертаю|возвращ|(?<![\p{L}])сі(?:в|ли)(?![\p{L}])|приземл|переліт|передислок|пуск|заход|нарізає|прямує|кружля|рубеж|увійшли|відмічено|відмічається|перебува|продовжують|південніше|північніше|акваторі", RegexOptions.IgnoreCase);
    static readonly Regex MoreRe = new(@"(?<![\p{L}])(?:ще|ещё|еще)\s+(?!\d+\s*(?:хв|мин|год|час|км|крилат|ракет|балісти|х-))(?:\d|один|одного|одна|два|дві|двох|три|трьох|чотир|п.ять|пар|груп|борт|з\s+(?:\d|двох|трьох))|нов(?:их|і)\s+борт|друг(?:а|ої)\s+груп", RegexOptions.IgnoreCase);
    static readonly Regex LandedRe = new(@"(?<![\p{L}])(?:сіл[иа]|сів|сели|сел)(?![\p{L}])|приземл|повернул(?:ися|ись|ись)|на аеродромах базування", RegexOptions.IgnoreCase);
    static readonly Regex ReturnRe = new(@"повертаю|повертаєт|возвращ|на аеродром вильоту|розвернул|развернул", RegexOptions.IgnoreCase);
    static readonly Regex LaunchedRe = new(@"(?:здійснил\w*|здійснено|відбул\w*|відбувся|зафіксован\w*|зафіксовано|відмічен\w*|відмічено|виконано|виконали|провели|произвели|были|був|були)\s+(?:\S+\s+){0,2}пуск\w*|пуск\w*\s+(?:ракет\w*\s+)?(?:х|x)\s*-?\s*\d+\s+(?:з|із|с)\s", RegexOptions.IgnoreCase);
    // «Пуск ракет Х-101 з бортів Ту-160», «+ пуски з ще 2 Ту-160», «Пусковий маневр бортами», «Ще пуски ракет з наступних бортів».
    static readonly Regex LaunchNowRe = new(@"(?:^|[\s+🚀‼❗!⚠️🔴])(?:пуск(?:и|ів)?\s+(?:з|із|ракет|х\s*-|крилат|надзвук|ще)|пусков\w+\s+маневр)", RegexOptions.IgnoreCase);
    // «примерно через час будут пуски ракета» (10.12 23:50 @kremen_sv) — прогноз.
    // «15хв до пусків ракет х22 з ту22м3» (22.12 22:35 @PoltavaRanger) — теж прогноз.
    static readonly Regex NotLaunchNowRe = new(@"загроз|(?<!\p{L})до\s+(?:\p{L}+\s+)?пуск|в разі|у разі|якщо|в случае|можлив|очіку|ймовірн|вірогідн|потенційн|орієнтовн|будуть|буде|будут|будет|через\s+(?:\p{L}+\s+)?(?:годин|час|хв|мин)|примерно|без пуск|\sне\s+(?:відміч|зафікс|фіксу|було|відбул|отмеч|фиксир)|можуть|могут|может|може\s", RegexOptions.IgnoreCase);
    // «Загроза пусків» / «пуски очікуємо» — не пуск; дивимось лише поруч зі словом «пуск», а не в усьому пості
    // («+ пуски ще 8 крилатих ракет з Ту-160. Загалом очікуємо 32 ракети» — пуск).
    static bool Launched(string t)
    {
        bool Near(Match m, Regex not) => !not.IsMatch(t[Math.Max(0, m.Index - 30)..Math.Min(t.Length, m.Index + m.Length + 45)]);
        return LaunchedRe.Matches(t).Any(m => Near(m, NotLaunchRe)) || LaunchNowRe.Matches(t).Any(m => Near(m, NotLaunchNowRe));
    }
    // «Орієнтовно о 00:00 літаки можуть увійти в зону пуску ракет Х-22 з дальністю до 500 км» (10.12 22:47) — прогноз, не пуск.
    static readonly Regex NotLaunchRe = new(@"(?<!\p{L})до\s+(?:\p{L}+\s+)?пуск|пуск\p{L}*[^.!?\n]{0,30}\sне\s+(?:відміч|зафікс|фіксу|було|відбул|отмеч|фиксир)|загроз|в разі|у разі|якщо|якби|в случае|ймовірн|вірогідн|вероятн|возможн|очікуєм|ожида|упродовж|протягом|зон\p{L}*\s+пуск|можуть|могут|увійти|войти|можлив\w*\s+пуск|очіку\w*\s+(?:\S+\s+){0,2}пуск|слідкуємо за можлив", RegexOptions.IgnoreCase);
    static readonly Regex TransferGuess = new(@"скоріш\p{L}*\s+за\s+все|скорее\s+всего|не\s+виключ|не\s+исключ|хоча\s+варіант|варіант\p{L}*\s+із\s+пуск"
        // «маршрут польоту поки уточнюється, ймовірно переліт», «Мета вильоту наразі невідома, йм.передислокація на Оленью»
        // (21.12 18:38) — здогад: група та сама, що «В повітрі 3 борти Ту-95МС з Українки», а не друга «переліт».
        + @"|(?:ймовірн\p{L}*|йм\.|можлив\p{L}*|вероятн\p{L}*|возможн\p{L}*)\s*(?:\p{L}+\s+)?(?:переліт|передислок|перебаз|перелет)", RegexOptions.IgnoreCase);
    static readonly Regex TransferRe = new(@"переліт|передислок|перебаз|перелетіл|перелетел|спорядж(?!ен\p{L}\s+ракет)", RegexOptions.IgnoreCase);
    static readonly Regex LinesRe = new(@"на пускових(?!\s+буд)|в районі (?:потенційних )?пускових|у районі (?:потенційних )?пускових|увійшли|заходят на пуск|заходять на пуск|перебувають в районі|на рубежах|в районе пусков", RegexOptions.IgnoreCase);
    static readonly Regex LinesWordRe = new(@"пускові|пускових|рубеж|рубіж", RegexOptions.IgnoreCase);
    static readonly Regex CircleRe = new(@"нарізає кола|нарізають кола|кружля|кружат|патрулю|барражу", RegexOptions.IgnoreCase);
    static readonly Regex EtaRe = new(@"(?:пускових|рубеж\w*|рубіж\w*|піліт|підліт|вихід|будуть|буде)[^.\n\d]{0,40}?(?<!\d)(\d{1,2})[:.](\d{2})(?!\d)", RegexOptions.IgnoreCase);
    static readonly Regex BortRe = new(@"борт", RegexOptions.IgnoreCase);
    static readonly Regex TacticalWordRe = new(@"су\s*-?\s*\d|сушк|тактичн|каб|петух|міг\s*-?\s*\d|миг\s*-?\s*\d|вертол|гелікоп", RegexOptions.IgnoreCase);

    static readonly Dictionary<string, int> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["один"] = 1, ["одного"] = 1, ["одна"] = 1, ["два"] = 2, ["дві"] = 2, ["двох"] = 2, ["двоє"] = 2, ["три"] = 3, ["трьох"] = 3, ["троє"] = 3,
        ["чотири"] = 4, ["чотирьох"] = 4, ["четыре"] = 4, ["пʼять"] = 5, ["п'ять"] = 5, ["п’ять"] = 5, ["пʼятьох"] = 5, ["п'ятьох"] = 5, ["п’ятьох"] = 5, ["пять"] = 5,
        ["шість"] = 6, ["шести"] = 6, ["сім"] = 7, ["вісім"] = 8,
    };

    record Hit(string Name, double Lat, double Lon, PlaceKind Kind, string Role, int At);

    /// Скільки бортів: «3х Ту-22М3», «5 бортів Ту-160», «~5х бортів стратегічних…», «пʼятьох бортів».
    static readonly Regex NotFlying = new(@"[^.!?\n]*(?:(?<!\p{L})(?:можуть|може|могут|может)\s+(?:\p{L}+\s+){0,2}(?:піднят|підійм|злет|зліт|вилет|вилітат|взлет|подня)\p{L}*|(?<!\p{L})(?:не|ні)\s+(?:вилітал|злітал|вылетал|взлетал|піднімал)\p{L}*|(?:виліт|зліт|вилет|взлет|взлёт)[^.!?\n]*(?:відсутн|отсутств|не\s+(?:підтвердж|подтвержд|фіксу|зафіксован))\p{L}*|(?<!\p{L})(?:будуть|будут)\s+(?:ще|еще|ещё)\s+(?:\d+\s*х?\s*)?ту-?\s*\d)[^.!?\n]*[.!?]*", RegexOptions.IgnoreCase);
    // «Зліт — ще 2 Ту-160: у повітрі перебувають вже 5» — разом п'ять, а не п'ять і ще два.
    static readonly Regex TotalRe = new(@"(?<!\p{L})(?:вже|уже|загалом|всього|разом|всего)\s+(\d{1,2})(?![\d:.])(?!\s*(?:крилат|ракет|год|хв))", RegexOptions.IgnoreCase);

    // «7х Ту-95мс з Оленьї. Також 5х Ту-160 з Українки», «7 Ту-95 и 5 Ту-160» — аеродром, число й фаза кожного типу лише зі
    // своєї частини поста. Інакше 20.11 на карті було 14 груп (Ту-160 «з Оленьї», Ту-95МС «з Українки») замість двох.
    static readonly Regex StrongCut = new(@"[\n.!?;]+|\s{2,}|(?=[⚠❗‼🔴🟧✈🛫])");
    static readonly Regex WeakCut = new(@"\s(?:та|і|й|и|а\s+також)\s|,|\+|/", RegexOptions.IgnoreCase);
    static readonly Regex JustJoin = new(@"^\S*\s*(?:та|і|й|и|,|\+|/)\s*(?:борт\p{L}*\s*)?$", RegexOptions.IgnoreCase);

    static readonly Regex SharedLead = new(@"(?<!\p{L})(?:(?:в|у)\s+(?:повітрі|воздухе)|виліт|вилет|зліт|взл[её]т|злетіли|вилетіли|взлетели|піднялис\p{L}*)(?!\p{L})", RegexOptions.IgnoreCase);

    static List<(string type, string text, int n)> PerType(string t, List<Match> strat)
    {
        var kinds = strat.Select(m => StratName(m.Groups["m"].Value)).ToList();
        if (kinds.Distinct().Count() == 1) return [(kinds[0], t, CountNear(t, strat[0].Index))];
        // «12 бортів Ту-95мс і Ту-160» — число спільне, поділити його між типами не можна.
        for (int i = 1; i < strat.Count; i++)
            if (kinds[i] != kinds[i - 1] && JustJoin.IsMatch(t[(strat[i - 1].Index + strat[i - 1].Length)..strat[i].Index]))
                return kinds.Distinct().Select(k => (k, t, 0)).ToList();
        int lead = StrongCut.Matches(t[..strat[0].Index]).LastOrDefault() is { } lm ? lm.Index + lm.Length : 0;
        if (Regex.Match(t[lead..strat[0].Index], @"^[^:]*:\s*") is { Success: true } colon) lead += colon.Length;
        var own = new Dictionary<string, StringBuilder>();
        // «В повітрі перебувають 7х Ту-95МС та 5х Ту-160» (20.11 03:41 @ua_radar_raket) — «в повітрі» про обидва типи.
        var shared = SharedLead.Match(t[lead..strat[0].Index]).Value;
        bool strong = true;
        int start = lead;
        // Абзац після останнього згаданого типу («Курс у напрямку пускових рубежів у Вологодській») — про всі.
        int last = strat[^1].Index, tail = t.IndexOf('\n', last); if (tail < 0) tail = t.Length;
        for (int i = 0; i < strat.Count; i++)
        {
            int end = tail; bool next = true;
            if (i + 1 < strat.Count)
            {
                if (kinds[i + 1] == kinds[i]) continue;
                int a = strat[i].Index + strat[i].Length;
                var gap = t[a..strat[i + 1].Index];
                var hard = StrongCut.Matches(gap).LastOrDefault();
                var cut = hard ?? WeakCut.Matches(gap).LastOrDefault();
                end = cut is null ? a : a + cut.Index;
                next = hard is not null;
            }
            if (!own.TryGetValue(kinds[i], out var sb)) own[kinds[i]] = sb = new StringBuilder();
            if (!strong && shared.Length > 0) sb.Append(shared).Append(' ');
            strong = next;
            sb.Append(t[start..end]).Append(".\n");
            start = end;
        }
        var res = new List<(string, string, int)>();
        foreach (var (k, sb) in own)
        {
            var part = sb.ToString();
            var m = StratRe.Matches(part).FirstOrDefault(x => StratName(x.Groups["m"].Value) == k);
            res.Add((k, t[..lead] + part + t[tail..], m is null ? 0 : CountNear(part, m.Index)));
        }
        return res;
    }

    static int CountNear(string t, int typeAt)
    {
        int from = Math.Max(0, typeAt - 50);
        var win = t[from..typeAt];
        int n = 0;
        foreach (Match m in Regex.Matches(win, @"(?<![\d:./\-\p{L}])(\d{1,2})(?![\d:./])\s*(?:-?\s*(?:х|x|×))?"))
            // «пуски ще 8 крилатих ракет з Ту-160» — 8 ракет, а не бортів.
            if (int.TryParse(m.Groups[1].Value, out var v) && v is > 0 and <= 30 && !Regex.IsMatch(win[(m.Index + m.Length)..], @"ракет|крилат|КРПБ|КРМБ|(?<!\p{L})КР(?!\p{L})|(?<!\p{L})[хx]-?\s*\d{2,3}|хв|км|год|цил|ціл", RegexOptions.IgnoreCase)
                // «Хвилин 5-10 і будуть на пускових ту22м3» (10.12 23:09 @PoltavaRanger) — час, а не 5 бортів.
                && !Regex.IsMatch(win[..m.Index], @"(?:хвилин\p{L}*|хв\.?|минут\p{L}*|годин\p{L}*|часов|через|о|в)\s*$", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(win[(m.Index + m.Length)..], @"^\s*[-–]\s*\d", RegexOptions.IgnoreCase)) n = v;
        if (n == 0)
            foreach (Match m in Regex.Matches(win, @"[\p{L}'’ʼ]+"))
                if (Words.TryGetValue(m.Value, out var v)) n = v;
        if (n == 0 && Regex.Match(t[typeAt..Math.Min(t.Length, typeAt + 25)], @"^\S+\s*(?:х|x|×)\s*(\d{1,2})\b") is { Success: true } a) n = int.Parse(a.Groups[1].Value);
        return n;
    }

    static readonly Regex PlaneWordRe = new(@"ту\s*-?\s*\d|су\s*-?\s*\d|міг|борт|літак|авіац|сушк|стратег", RegexOptions.IgnoreCase);
    static readonly Regex OtherWordRe = new(@"ракет|ціл[ьі]|бпла|шахед|реактив|балістик|дрон|каб", RegexOptions.IgnoreCase);

    static List<Hit> Hits(string t)
    {
        // Речення лише про ракети («Крилаті ракети Х-101 пролітають Воронезьку…») — не про літаки: місця з них не беремо.
        var sb = new StringBuilder(t);
        foreach (Match sm in Regex.Matches(t, @"[^.!?\n]+"))
            if (OtherWordRe.IsMatch(sm.Value) && !PlaneWordRe.IsMatch(sm.Value))
                for (int k = sm.Index; k < sm.Index + sm.Length; k++) sb[k] = ' ';
        t = sb.ToString();
        var hits = new List<Hit>();
        for (int i = 0; i < Places.Length; i++)
            foreach (Match m in PlaceRes[i].Matches(t))
            {
                if (hits.Any(h => m.Index >= h.At && m.Index < h.At + 3)) continue;
                // Контекст — у межах речення.
                int s = Math.Max(0, m.Index - 70);
                int cut = t.LastIndexOfAny(new[] { '.', '!', '?', '\n', ';' }, Math.Max(0, m.Index - 1));
                if (cut >= s && cut < m.Index) s = cut + 1;
                var before = t[s..m.Index];
                var p = Places[i];
                // «з аеродрому Оленья» — звідки; «цілі з Брянської області» (про ракети) — ні те, ні се.
                string role = OriginBefore.IsMatch(before)
                        ? (p.kind != PlaceKind.Region || Regex.IsMatch(before, @"аеродром|аэродром|ае\.?|аер\.?|тот|авіабаз|авиабаз", RegexOptions.IgnoreCase) ? "from" : "fromRegion")
                    // «підліт до пускових рубежів в межах Самарської», «рубежі (Брянська/Орловська)» — де рубежі, тобто куди.
                    : Regex.IsMatch(before, @"рубеж\w*|рубіж\w*|підліт\w*\s+до", RegexOptions.IgnoreCase) && !Regex.IsMatch(before, @"(?:над|південніше|північніше|західніше|східніше|увійшли\s+\S+\s+\S+\s+\S+)\s*$", RegexOptions.IgnoreCase) ? "to"
                    : StrongPosBefore.IsMatch(before) ? "pos"
                    : DestBefore.IsMatch(before) ? "to" : "pos";
                if (role == "skip") continue;
                // «в районе Брянска они будут в 22:35», «о 22:30 будуть в Брянській області» (22.12) — куди, а не де зараз.
                if (role == "pos" && (Regex.IsMatch(t[(m.Index + m.Length)..], @"^\p{L}*(?:\s+област\p{L}*)?\s+(?:(?:они|вони)\s+)?(?:будут|будуть)(?!\p{L})", RegexOptions.IgnoreCase)
                        || Regex.IsMatch(before, @"(?<!\p{L})(?:будут|будуть)\s+(?:вже\s+|уже\s+)?(?:в|у|над|біля)\s+(?:район[іе]\s+|межах\s+)?$", RegexOptions.IgnoreCase))) role = "to";
                double lat = p.lat, lon = p.lon;
                // «південніше Орла» — трохи вбік від міста.
                if (Regex.Match(before, @"(південніше|южнее|північніше|севернее|західніше|западнее|східніше|восточнее)\s*$", RegexOptions.IgnoreCase) is { Success: true } side)
                {
                    var b = side.Value.ToLowerInvariant() switch { var x when x.StartsWith("півд") || x.StartsWith("юж") => 180.0, var x when x.StartsWith("півн") || x.StartsWith("сев") => 0.0, var x when x.StartsWith("зах") || x.StartsWith("зап") => 270.0, _ => 90.0 };
                    var q = ThreatGeo.Move((lat, lon), b, 60);
                    (lat, lon) = q;
                }
                hits.Add(new Hit(p.name, lat, lon, p.kind, role, m.Index));
            }
        return hits.OrderBy(h => h.At).ToList();
    }

    static (string name, double lat, double lon)? Avg(IEnumerable<Hit> hs)
    {
        var l = hs.GroupBy(h => h.Name).Select(g => g.First()).ToList();
        if (l.Count == 0) return null;
        return (string.Join(" / ", l.Select(h => h.Name)), l.Average(h => h.Lat), l.Average(h => h.Lon));
    }

    /// Пост монітора → оновлення груп. true — щось змінилось (перемалювати карту).
    public static bool Ingest(string text, string src, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = StripReadiness(text.Replace(' ', ' '));
        // «Ту-95 ще не вилітали», «інформація про виліт Ту-95мс відсутня», «протягом ночі будуть ще Ту-95» — цих бортів у небі нема.
        t = NotFlying.Replace(t, " ").Trim();
        if (t.Length == 0 || DoneTransfer.IsMatch(t) && !Regex.IsMatch(t, @"зліт|злет|виліт|вилет|в повітрі|у повітрі|в воздухе", RegexOptions.IgnoreCase)) return false;
        // Довгі огляди («Ситуація станом на…», «ворог планує…») — не про політ зараз.
        if (t.Length > 450 || NewsRe.IsMatch(t) || !ActiveRe.IsMatch(t)) return false;
        lock (_gate)
        {
            var strat = StratRe.Matches(t).ToList();
            if (strat.Count > 0)
            {
                bool any = false;
                foreach (var (type, part, n) in PerType(t, strat)) any |= Apply(part, src, now, type, true, n);
                return any;
            }
            // «Ще пуски ракет з наступних бортів», «Відмічені пуски Х-22» без типу літака — до свіжої групи на рубежах.
            if (Launched(t) && !TacticalWordRe.IsMatch(t))
            {
                string? want = Regex.IsMatch(t, @"х\s*-?\s*(?:22|32)(?!\d)", RegexOptions.IgnoreCase) ? "Ту-22М3"
                    : Regex.IsMatch(t, @"х\s*-?\s*(?:101|555)(?!\d)", RegexOptions.IgnoreCase) ? "" : null;
                if ((want is not null || BortRe.IsMatch(t))
                    && _groups.Where(g => g.Strategic && g.Phase is Phase.Up or Phase.Lines or Phase.Launched && now - g.Seen < TimeSpan.FromMinutes(90)
                                          && (want is null || (want == "" ? g.Type != "Ту-22М3" : g.Type == want)))
                              .OrderBy(g => g.Phase == Phase.Lines ? 0 : g.Phase == Phase.Launched ? 1 : 2).ThenByDescending(g => g.Seen).FirstOrDefault() is { } lg)
                    return Apply(t, src, now, lg.Type, true, 0);
            }
            // «Борти в Смоленській області» без типу — до свіжої групи стратегів (≤ 60 хв).
            if (BortRe.IsMatch(t) && !TacticalWordRe.IsMatch(t)
                && _groups.Where(g => g.Strategic && g.Phase is Phase.Up or Phase.Lines && now - g.Seen < TimeSpan.FromMinutes(60)).OrderByDescending(g => g.Seen).FirstOrDefault() is { } fresh
                && Hits(t).Any(h => h.Role == "pos" && h.Kind == PlaceKind.Region))
                return Apply(t, src, now, fresh.Type, true, 0);
            // Тактична авіація — лише над морями / окупованим півднем.
            var tac = TacRe.Matches(t).ToList();
            if (tac.Count > 0 && Hits(t).Any(h => h.Kind == PlaceKind.Sea))
            {
                var names = tac.Select(m => m.Groups["s"].Success ? "Су-34/35" : $"{(m.Groups["t"].Value.ToLowerInvariant() == "су" ? "Су" : "МіГ")}-{m.Groups["m"].Value}").Distinct().ToList();
                // Ті самі борти від різних каналів: «2 борти Су-34 над Кримом», «1х Су-35, 2х Су-34», «1x Су-34 и 2х Су-35»
                // (14.12 19:06–19:13) — одна група, а не три («Су-34», «Су-35/Су-34», «Су-34/Су-35»).
                bool moreTac = MoreRe.IsMatch(t);
                var tpos = Avg(Hits(t).Where(h => h.Role == "pos"));
                var same = moreTac ? null : _groups.Where(g => !g.Strategic && g.Phase != Phase.Landed && now - g.Seen < TimeSpan.FromMinutes(30)
                                                          && g.Type.Split('/').Intersect(names).Any()
                                                          && !(tpos is { } tp && g.PosAt_(now) is { } gp && ThreatGeo.Km(gp, (tp.lat, tp.lon)) > 250))
                                                   .OrderByDescending(g => g.Seen).FirstOrDefault();
                var tacType = string.Join("/", (same is null ? names : same.Type.Split('/').Union(names)).OrderBy(x => x, StringComparer.Ordinal));
                if (same is not null) same.Type = tacType;
                return Apply(t, src, now, tacType, false, CountNear(t, tac[0].Index));
            }
            return false;
        }
    }

    // «18 бортів Ту-160, Ту-95мс і Ту-22м3 перебувають у готовності до масованої атаки» (21.12 12:52 @totallzrada),
    // «До обстрілу готові: ⏎ 4 борти Ту-95МС на Оленьї ⏎ 5 бортів Ту-160 на Українці» (20:29 @veselyy_pivden), «Борти Ту-160 мають
    // вилітати незабаром», «можуть бути бойові вильоти» — готовність і прогноз, а не політ: на карті були три групи ×18
    // «летять · Брянська / Курська → Ростовська / Крим». Такі рядки викидаємо; «Додатково у повітрі 3 борти…» лишається.
    static readonly Regex ReadyRe = new(
        @"готовн|(?<!\p{L})готов[іиы](?!\p{L})|можуть\s+(?:бути\s+)?(?:\p{L}+\s+)?(?:вильот|вилет|злет|зліт)|мають\s+вилітати|можуть\s+вилетіти|очікуємо|ожидаем|ймовірн\p{L}*\s+атак|вероятн\p{L}*\s+атак"
        // «Протягом цієї ночі ймовірно буде бойовий виліт Ту-95мс/Ту-160 та Ту-22м3» (22.12 18:28 @krolevetsnews) — за 3 год до
        // справжнього зльоту на карті «летіли» три групи; «10 хвилин тому міг відбутись виліт» (21:22 @monitorwarr) — не факт і не ×10.
        // «Зліт Ту-22М3, можливий бойовий виліт» — зліт уже названо, це лишається.
        + @"|(?<!(?:зл[іе]т|вил[іе]т|взл[её]т|вылет|в\s+повітрі|в\s+воздухе|зафіксован|зафиксирован|фіксу|фиксиру)[^.!?\n]*)(?<!\p{L})(?:буде|будуть|будет|будут|міг|могл[аои]|мог|можлив\p{L}*|возмож\p{L}*|ймовірн[іи]\p{L}*)\s+(?:\p{L}+\s+){0,2}(?:вил[іеь]т|вильот|зл[іе]т|зльот|взл[её]т|вылет)",
        RegexOptions.IgnoreCase);
    static readonly Regex AtBaseRe = new(@"^\W*\d+\s*(?:х\s*)?борт\p{L}*\s+Ту-?\s?\d+\p{L}*\s+(?:на|в|у)\s+\p{Lu}", RegexOptions.IgnoreCase);

    // «Якщо це бойовий виліт, то прибуття в район Вологди (пускові рубежі) 2:30–3:30» (21.12 18:45 @InfoROMen) — умова, а не де
    // борти зараз: група з Українки «опинилась» у Вологодській області й стала на карті.
    static readonly Regex IfSentence = new(@"(?:^|(?<=[.!?\n]))\s*(?:якщо|если|у разі|в разі|в случае)\b[^.!?\n]*[.!?]?"
        // «Нас це стосувалось би, якби вони були в акваторії Азовського моря» (10.12 23:10 @shovnebi) — умова: Ту-22М3 не над Азовом.
        + @"|(?<!\p{L})(?:якби|если\s+бы|стосувал\p{L}*\s+б|было\s+бы)(?!\p{L})[^.!?\n]*"
        // «…виліт 2 бортів Ту-22м3 з Оленегорска, якщо аналогічно на пускові в Брянській…» (10.12 23:51) — умова з коми.
        + @"|,\s*(?:якщо|если)(?!\p{L})[^.!?\n]*", RegexOptions.IgnoreCase);

    // «Впродовж доби противник виконав передислокацію … 4х Ту-95мс Українка → Оленья» (21.12 18:19 @war_monitor), «Здійснено
    // додаткові передислокації», «передислокував 3 борти», «Чотири борти передислокувались» — уже сіли там, а не летять зараз.
    static readonly Regex DoneTransfer = new(
        @"викона\p{L}*\s+(?:\p{L}+\s+)?передислок|здійснен\p{L}*\s+(?:\p{L}+\s+)?передислок|передислокува(?:в|ла|ли|лись|лися)(?!\p{L})|передислоцирова(?:л|ли|лись)(?!\p{L})|перебазува(?:в|ли|лись)(?!\p{L})|(?:бул[аио]|було|были)\s+(?:\p{L}+\s+)?пере(?:дислокован|базован|дислоцирован)\p{L}*|дозавершу\p{L}*\s+(?:\p{L}+\s+){0,4}передислок",
        RegexOptions.IgnoreCase);

    static string StripReadiness(string t)
    {
        t = IfSentence.Replace(t, " ");
        if (!ReadyRe.IsMatch(t)) return t;
        var keep = new List<string>();
        bool header = false;
        foreach (var line in t.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0) { keep.Add(line); continue; }
            // Речення з готовністю/прогнозом — геть; заголовок «До обстрілу готові:» — разом зі списком під ним.
            if (ReadyRe.IsMatch(l))
            {
                header = l.TrimEnd().EndsWith(':');
                var rest = string.Join(" ", Regex.Split(l, @"(?<=[.!?])\s+").Where(x => !ReadyRe.IsMatch(x)));
                if (rest.Trim().Length > 0 && ActiveRe.IsMatch(rest)) keep.Add(rest);
                continue;
            }
            if ((header || AtBaseRe.IsMatch(l)) && !ActiveRe.IsMatch(l)) continue;
            header = false;
            keep.Add(line);
        }
        return string.Join("\n", keep).Trim();
    }

    static int Rank(Phase p) => p switch { Phase.Lines => 1, Phase.Launched => 2, Phase.Return => 3, Phase.Landed => 4, _ => 0 };

    /// «На пускових рубежах» зараз, а не прогноз «на пускових будуть о 05:30» / «в районі пускових рубежів — 05:40».
    static bool OnLines(string t)
    {
        var m = LinesRe.Match(t);
        if (!m.Success) return false;
        var after = t.Substring(m.Index, Math.Min(55, t.Length - m.Index));
        var before = t[Math.Max(0, m.Index - 30)..m.Index];
        // «На пускових рубежах орієнтовно 4-5 ранку» (22.12 22:16, щойно злетіли) — прогноз.
        return !Regex.IsMatch(after, @"\d{1,2}[:.]\d{2}|будуть|буде|орієнтовн|ориентировочн|ймовірн|приблизн|(?:близько|о|об|після|за|через|десь)\s+\d|через\s+(?:годин|час|пів)|\d\s*(?:ранку|ночі|вечора|утра|ночи|год|хв)", RegexOptions.IgnoreCase) && !Regex.IsMatch(before, @"в разі|якщо|очіку|будуть|буде|ймовірн|орієнтовн|через|ще летіти", RegexOptions.IgnoreCase);
    }

    // «Попередні 3 борти після пусків КР повертаються на аеродроми базування» у пості про другу групу (10.12 23:56
    // @operatyvnohlep: «В повітрі ще перебувають 2 Ту-22М3… у зону пусків прибудуть після 00:30») — про першу групу.
    static readonly Regex PrevReturnRe = new(@"(?<!\p{L})(?:попередн|перш|первые|предыдущ)\p{L}*\s+(?:\d+\s*(?:х\s*)?)?(?:борт|літак|самол|ту-?\s*\d)[^.!?\n]*(?:повертаю|возвращ|розверн|разверн)[^.!?\n]*[.!?]?", RegexOptions.IgnoreCase);

    // Той самий текст того самого каналу ще раз («6 бортів… в районі Твері», 22.12 22:31 і 22:35) — місце вже застаріле.
    static readonly Dictionary<string, DateTime> _said = new();

    static bool Apply(string t, string src, DateTime now, string type, bool strategic, int n)
    {
        if (PrevReturnRe.Match(t) is { Success: true } prm && t.Replace(prm.Value, " ").Trim() is { Length: > 10 } restT)
        {
            var prev = _groups.Where(x => x.Type == type && x.Phase is Phase.Launched or Phase.Lines or Phase.Return).OrderBy(x => x.First).FirstOrDefault();
            if (prev is not null && prev.Phase != Phase.Return) { prev.Phase = Phase.Return; prev.PhaseAt = now; if (prev.OriginPos is { } op) { prev.Dest = op; prev.DestName = prev.Origin; } }
            if (prev is not null) prev.Seen = now;
            t = restT;
        }
        var hits = Hits(t);
        if (!strategic) hits = hits.Where(h => h.Kind == PlaceKind.Sea).ToList();
        // «пуски … з Самарської області» — звідти й пускали: це місце літаків.
        if (Launched(t)) hits = hits.Select(h => h.Role == "fromRegion" ? h with { Role = "pos" } : h).ToList();
        var from = hits.FirstOrDefault(h => h.Role == "from");
        var pos = Avg(hits.Where(h => h.Role == "pos" && h.Kind != PlaceKind.Airfield || h.Role == "pos" && !hits.Any(x => x.Role == "from")));
        var dest = Avg(hits.Where(h => h.Role == "to"));

        Phase? ph = LandedRe.IsMatch(t) ? Phase.Landed
            : ReturnRe.IsMatch(t) ? Phase.Return
            : Launched(t) ? Phase.Launched
            // «скоріш за все, мова йде про передислокацію, хоча варіант із пусками я б не виключав» (12.12 09:27 @PhantomChe) —
            // здогад, а не факт: група лишається бойовою, а не роздвоюється на «летять» і «переліт».
            : TransferRe.IsMatch(t) && !LinesWordRe.IsMatch(t) && !TransferGuess.IsMatch(t) ? Phase.Transfer
            : OnLines(t) ? Phase.Lines
            : null;
        bool more = MoreRe.IsMatch(t);
        bool takeoff = Regex.IsMatch(t, @"зліт|злет|виліт|вилет|в повітрі|у повітрі|в воздухе", RegexOptions.IgnoreCase);

        var mine = _groups.Where(g => g.Type == type && g.Phase != Phase.Landed).ToList();
        Group? g = null;
        if (ph is Phase.Return)
            g = mine.Where(x => x.Phase is not (Phase.Return or Phase.Transfer)).OrderBy(x => x.Phase == Phase.Launched ? 0 : x.Phase == Phase.Lines ? 1 : 2).ThenBy(x => x.First).FirstOrDefault()
                ?? mine.Where(x => x.Phase != Phase.Transfer).OrderByDescending(x => x.Seen).FirstOrDefault();
        else if (ph is Phase.Launched)
            g = mine.Where(x => x.Phase is Phase.Lines or Phase.Up).OrderBy(x => x.Phase == Phase.Lines ? 0 : 1).ThenBy(x => x.First).FirstOrDefault()
                ?? mine.Where(x => x.Phase == Phase.Launched || x.AutoReturn).OrderByDescending(x => x.Seen).FirstOrDefault()
                ?? mine.Where(x => now - x.Seen < TimeSpan.FromHours(3)).OrderByDescending(x => x.Seen).FirstOrDefault();
        else if (ph is Phase.Landed)
            g = mine.Where(x => x.Phase == Phase.Return).OrderBy(x => x.First).FirstOrDefault() ?? mine.OrderBy(x => x.First).FirstOrDefault();
        else if (more && ph is null or Phase.Up && !takeoff && from is null && n > 0
                 && mine.Where(x => !x.More && x.Phase is Phase.Up or Phase.Lines or Phase.Launched && x.N >= n && now - x.Seen < TimeSpan.FromHours(3))
                        .OrderByDescending(x => x.Seen).FirstOrDefault() is { } part)
        {
            // «Ще 2х Ту160 наближаються до пускових рубежів» (11.12 08:34 @vin_info_ppo), коли в повітрі вже 5 Ту-160 з Українки —
            // ті самі борти з п'яти (без зльоту й аеродрому), а не друга група ×2; до неї потім чіплялись перепости «в повітрі 5»
            // і на карті було три групи по ×5.
            part.Seen = now;
            return false;
        }
        else if (more && ph is null or Phase.Up && n > 0 && TotalRe.Match(t) is { Success: true } tm && int.Parse(tm.Groups[1].Value) is var total && total > n
                 && mine.Where(x => x.Phase != Phase.Transfer && (x.N == total || x.N == total - n)).OrderByDescending(x => x.Seen).FirstOrDefault() is { } whole)
        {
            bool grew = whole.N != total;
            whole.N = total; whole.Seen = now;
            return grew;
        }
        else if (more && ph is null or Phase.Up)
            // «Ще 2 борти» — нова група, але ті самі «ще 2» від п'яти каналів за 20 хв — одна.
            // «Також у небі ще пара бомбардувальників Ту-22М3» (11.12 00:23 @newspn) через 33 хв — та сама друга пара, що ще летить.
            g = mine.Where(x => x.More && (now - x.First < TimeSpan.FromMinutes(25) || Rank(x.Phase) < 3 && now - x.Seen < TimeSpan.FromMinutes(60))
                                && (x.N == 0 || n == 0 || x.N == n)).OrderByDescending(x => x.First).FirstOrDefault();
        else
        {
            // Повтор старої новини («є інформація про виліт…» уже після пусків) — та сама група, не нова.
            // Переліт між аеродромами (передислокація) — окрема група: бойовий виліт до неї не чіпляємо.
            var recent = mine.Where(x => (x.Phase == Phase.Transfer) == (ph == Phase.Transfer) && (Rank(x.Phase) < 3 || now - x.Seen < TimeSpan.FromHours(1))).ToList();
            // «Зліт 4 Ту-22М3 з Оленьї», а за 10 хв «це передислокація» про той самий зліт — та сама група, тепер перелітна.
            if (ph is Phase.Transfer && from is not null && recent.Count == 0
                && mine.Where(x => x.Phase == Phase.Up && x.Origin == from.Name && now - x.First < TimeSpan.FromHours(1) && (n == 0 || x.N == 0 || x.N == n))
                       .OrderByDescending(x => x.Seen).FirstOrDefault() is { } same)
                recent.Add(same);
            // Навпаки: «Переліт 4 Ту-95МС з Українки на Якутію» (@eRadarrua), а за хвилину «В повітрі 4 Ту-95МС з Українки.
            // Ймовірно тренування» (@Angry_Pol, 18.12 08:03) — той самий виліт, а не друга бойова група.
            if (ph is null or Phase.Up && takeoff && from is not null && recent.Count == 0
                && mine.Where(x => x.Phase == Phase.Transfer && x.Origin == from.Name && now - x.First < TimeSpan.FromHours(1) && (n == 0 || x.N == 0 || x.N == n))
                       .OrderByDescending(x => x.Seen).FirstOrDefault() is { } tr)
                recent.Add(tr);
            // Перепост «В повітрі 5 Ту-160 з аеродрому «Українка»» (11.12 08:36, 09:15) — та група, що злетіла з Українки,
            // навіть якщо вона вже відстрілялась, а не новіша з іншим числом.
            if (takeoff && from is not null && recent.Where(x => x.Origin == from.Name && (n == 0 || x.N == 0 || x.N == n))
                                                      .OrderByDescending(x => x.Seen).FirstOrDefault() is { } sameOrigin)
                g = sameOrigin;
            else if (pos is { } pp && recent.Count(x => Rank(x.Phase) < 2) > 1)
                g = recent.Where(x => Rank(x.Phase) < 2).OrderBy(x => x.PosAt_(now) is { } q ? ThreatGeo.Km(q, (pp.lat, pp.lon)) : 1e9).First();
            else g = recent.OrderBy(x => Rank(x.Phase) < 3 ? 0 : 1).ThenByDescending(x => x.Seen).FirstOrDefault();
            // Перепост старого «В повітрі 3 … Ту-22М3» (10.12 23:52 @zlatopil24_7), коли вже летить і друга група ×2, —
            // про групу ×3, а не «×2 стало ×3».
            if (g is not null && n > 0 && g.N > 0 && g.N != n && !more
                && mine.Where(x => x != g && x.N == n && now - x.Seen < TimeSpan.FromHours(3)).OrderByDescending(x => x.Seen).FirstOrDefault() is { } eqN)
                g = eqN;
            // Новий зліт з аеродрому, а стара група давно відстрілялась — це новий виліт.
            // (Повтори старої новини про зліт годинами пізніше — та сама група.)
            if (g is not null && takeoff && from is not null && Rank(g.Phase) >= 3 && now - g.PhaseAt > TimeSpan.FromHours(3)) g = null;
            // «Зліт 2 бортів Ту-95МС з Оленегорська, тренування» (21.12 22:18), а група ×3 з Українки ще над Сибіром — новий виліт
            // з іншого аеродрому, а не та сама група (вона «перестрибнула» на Мурманщину ×2).
            // Те саме число бортів, а аеродром інший («5 ту-160 с оленьи», хоча злетіли з Українки) — помилка в пості, група та сама.
            if (g is not null && takeoff && from is not null && n > 0 && g.N == n && g.Origin.Length > 0 && g.Origin != from.Name && g.Phase != Phase.Transfer
                && now - g.First < TimeSpan.FromHours(12) && Rank(g.Phase) < 3) from = null;
            if (g is not null && takeoff && from is not null && g.Origin.Length > 0 && g.Origin != from.Name
                && g.PosAt_(now) is { } gq && ThreatGeo.Km(gq, (from.Lat, from.Lon)) > 300) g = null;
            if (g is null && !takeoff && !more && ph is null && pos is null && dest is null)
                return false; // «борти» без місця й без групи — нічого не знаємо
        }
        if (ph is Phase.Landed && g is null) return false;
        if (ph is Phase.Return && g is null && pos is null && dest is null && from is null) return false;

        // На рубежах / підлітають до рубежів у X — то вони вже біля X.
        if (pos is null && dest is { } dd && (ph is Phase.Lines or Phase.Launched || Regex.IsMatch(t, @"підлітають|підлітає|залітають|подлетают|заходят|заходять", RegexOptions.IgnoreCase)))
            pos = dd;
        // «Ту-160 здійснили пуски крилатих ракет. Підліт ближче до 10-ї ранку!» (25.12 13:51, один канал, перемир'я, жодного борту в
        // повітрі) — «пуски ракет» до вечора. Пуски без відомого вильоту й місця чекають другого каналу (20 хв).
        if (g is null && strategic && ph is Phase.Launched && pos is null && from is null)
        {
            bool second = _loneLaunch.TryGetValue(type, out var ll) && ll.src != src && now - ll.at < TimeSpan.FromMinutes(20);
            if (!second) { _loneLaunch[type] = (src, now); return false; }
        }
        bool created = false;
        if (g is null)
        {
            g = new Group { Id = ++_nextId, Type = type, Strategic = strategic, First = now, Kmh = Speed(type), More = more, Phase = ph ?? Phase.Up, PhaseAt = now };
            _groups.Add(g);
            created = true;
            // Бойовий зліт з аеродрому X — перелітні групи на X уже там (повтор старої новини «передислокація на Оленью»).
            if (from is not null && ph is null or Phase.Up)
                _groups.RemoveAll(x => x != g && x.Type == type && x.Phase == Phase.Transfer && x.DestName == from.Name);
        }
        var before = (g.Phase, g.N, g.Pos, g.Dest, g.Eta, g.Where);

        // Більше число — одразу; менше — коли його назвало більше каналів, ніж теперішнє (перепости «виліт 3х Ту-160» після
        // уточнення «5 бортів» 19.11 22:26–22:51 перемикали групу ×3 ↔ ×5).
        if (n > 0)
        {
            if (g.N == 0 || created || n > g.N) { g.N = n; g.Votes.Clear(); }
            g.Votes[src] = n;
            if (n < g.N && takeoff && from is not null && g.Votes.Values.Count(v => v == n) > g.Votes.Values.Count(v => v == g.N)) g.N = n;
        }
        if (from is not null && (g.Origin.Length == 0 || takeoff || ph is Phase.Transfer))
        {
            g.Origin = from.Name;
            g.OriginPos = (from.Lat, from.Lon);
            if (g.Pos is null && pos is null) { g.Pos = g.OriginPos; g.PosAt = now; g.Where = from.Name; }
        }
        // Фаза лише вперед: запізнілий пост «летять до рубежів» не скасовує пуски.
        if (ph is { } p && p != g.Phase && (Rank(p) > Rank(g.Phase) || p == Phase.Transfer && g.Phase == Phase.Up || p == Phase.Launched && g.AutoReturn))
        { g.Phase = p; g.PhaseAt = now; g.AutoReturn = false; }
        // Перепост про зліт («з аеродрому «Українка» піднялися 5 Ту-160», 11.12 08:31) про групу, що вже на рубежах над
        // Самарською областю, — не повертає її на аеродром.
        if (pos is { } fp && !created && (Rank(g.Phase) >= 1 || g.Pos is { } gp0 && ThreatGeo.Km(gp0, (fp.lat, fp.lon)) > 300 && now - g.First > TimeSpan.FromHours(1))
            && (from is not null && ThreatGeo.Km((fp.lat, fp.lon), (from.Lat, from.Lon)) < 50 || g.OriginPos is { } op0 && ThreatGeo.Km((fp.lat, fp.lon), op0) < 50)
            && ph is not Phase.Landed)
            pos = null;
        var said = src + "|" + type + "|" + t;
        bool repeat = _said.TryGetValue(said, out var sa) && now >= sa && now - sa < TimeSpan.FromMinutes(30);
        if (!repeat) { if (_said.Count > 500) _said.Clear(); _said[said] = now; }
        if (repeat && !created) pos = null;
        if (pos is { } np)
        {
            var cur = g.PosAt_(now);
            if (cur is { } c && ThreatGeo.Km(c, (np.lat, np.lon)) > 30) g.Heading = ThreatGeo.Bearing(c, (np.lat, np.lon));
            g.Pos = (np.lat, np.lon); g.PosAt = now; g.Where = np.name;
        }
        else if (g.PosAt_(now) is { } cur && g.Pos is not null)
        { g.Pos = cur; g.PosAt = now; } // точку переносимо в «зараз», щоб нова мета рахувалась звідси

        if (dest is { } nd) { g.Dest = (nd.lat, nd.lon); g.DestName = nd.name; }
        else if (g.Phase == Phase.Return)
        {
            if (Regex.IsMatch(t, @"далек\w+ сход|дальн\w+ восто", RegexOptions.IgnoreCase)) { g.Dest = (51.17, 128.45); g.DestName = "Українка"; }
            else if (g.OriginPos is { } op) { g.Dest = op; g.DestName = g.Origin; }
            else { g.Dest = null; g.DestName = ""; }
        }
        else if (g.Type == "Ту-22М3" && g.Phase == Phase.Up && LinesWordRe.IsMatch(t) && g.Dest is null)
        { g.Dest = Kh22Lines; g.DestName = "пускові рубежі"; }
        if (g.Phase is Phase.Lines or Phase.Launched) { g.Dest = null; g.DestName = ""; if (g.Pos is null && g.Type == "Ту-22М3") { g.Pos = Kh22Lines; g.PosAt = now; g.Where = "пускові рубежі (Брянська / Орловська)"; } }
        // Біля мети (≤ 40 км) — уже там.
        if (g.Pos is { } gp && g.Dest is { } gd && ThreatGeo.Km(gp, gd) < 40 && g.Phase != Phase.Return) { g.Dest = null; g.DestName = ""; }
        if (!strategic) g.Circling = CircleRe.IsMatch(t);

        if (EtaRe.Match(t) is { Success: true } em && int.TryParse(em.Groups[1].Value, out var hh) && hh < 24)
            g.Eta = $"{hh:00}:{em.Groups[2].Value}";
        g.Seen = now;
        g.Srcs.Add(src);
        return created || before != (g.Phase, g.N, g.Pos, g.Dest, g.Eta, g.Where);
    }

    /// Старіння: пуски → повертаються; сіли / долетіли додому / давно мовчать — зникають.
    public static bool Sweep(DateTime now)
    {
        lock (_gate)
        {
            bool changed = false;
            foreach (var g in _groups.ToList())
            {
                if (g.Phase == Phase.Launched && now - g.PhaseAt > TimeSpan.FromMinutes(60))
                {
                    if (g.PosAt_(now) is { } c) { g.Pos = c; g.PosAt = now; }
                    g.Phase = Phase.Return; g.PhaseAt = now; g.AutoReturn = true;
                    if (g.OriginPos is { } op) { g.Dest = op; g.DestName = g.Origin; }
                    changed = true;
                }
                var quiet = now - g.Seen;
                bool home = g.Dest is { } d && g.Phase is Phase.Return or Phase.Transfer && g.Pos is { } p0 && ThreatGeo.Km(p0, d) > 50
                            && g.PosAt_(now) is { } p && ThreatGeo.Km(p, d) < 20;
                bool gone = home
                    || !g.Strategic && quiet > TimeSpan.FromMinutes(40)
                    || g.Phase switch
                    {
                        Phase.Landed => now - g.PhaseAt > TimeSpan.FromMinutes(15),
                        Phase.Return => quiet > TimeSpan.FromHours(3),
                        Phase.Lines => quiet > TimeSpan.FromHours(4),
                        Phase.Launched => quiet > TimeSpan.FromHours(3),
                        // «Переліт 4 Ту-95МС з Українки на Якутію, тренування» (18.12 08:03) — далекий схід, Україні не загрожує:
                        // не тримаємо його в «літаках» 10 годин (о 09:10 ще висів у списку).
                        Phase.Transfer => quiet > (FarEast(g, now) ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(10)),
                        _ => quiet > TimeSpan.FromHours(g.Type == "Ту-22М3" ? 6 : 12),
                    };
                if (gone) { _groups.Remove(g); changed = true; }
            }
            return changed;
        }
    }

    public static string PhaseText(Group g) => g.Phase switch
    {
        Phase.Up => g.Strategic ? (g.Dest is null && g.DestName.Length == 0 ? "у повітрі" : "летять") : (g.Circling ? "кружляє" : "у повітрі"),
        Phase.Lines => "на пускових рубежах",
        Phase.Launched => "пуски ракет",
        Phase.Return => "повертаються",
        Phase.Landed => "сіли",
        Phase.Transfer => "переліт",
        _ => "",
    };

    static string PhaseKey(Phase p) => p switch
    {
        Phase.Up => "up", Phase.Lines => "lines", Phase.Launched => "launched", Phase.Return => "return", Phase.Landed => "landed", _ => "transfer",
    };

    /// Ракети, які несе тип (для підказки).
    public static string Weapon(string type) => type switch
    {
        "Ту-22М3" => "Х-22/32", "Ту-95МС" or "Ту-160" => "Х-101/555", _ => "",
    };

    /// Група близько до України (≤ 1300 км від центру) — показуємо на карті (притиснутою до краю).
    /// Група за тисячі км від України (Українка, Якутія) і летить не до нас.
    static bool FarEast(Group g, DateTime now) => g.PosAt_(now) is { } p && ThreatGeo.Km(p, (49.0, 31.5)) > 2500
        && (g.Dest is not { } d || ThreatGeo.Km(d, (49.0, 31.5)) > 2500);

    public static bool Near(Group g, DateTime now) => g.PosAt_(now) is { } p && ThreatGeo.Km(p, (49.0, 31.5)) <= 1300;

    /// Рядок для бота / «Зараз»: «✈ Ту-22М3 ×3 — летять · Орловська обл. → пускові рубежі (з Оленья) · рубежі ~00:40».
    public static string Line(Group g, DateTime now)
    {
        var sb = new StringBuilder("✈ ").Append(g.Type);
        if (g.N > 1) sb.Append(" ×").Append(g.N);
        sb.Append(" — ").Append(PhaseText(g));
        if (g.Where.Length > 0 && g.Where != g.Origin) sb.Append(" · ").Append(g.Where);
        if (g.DestName.Length > 0) sb.Append(" → ").Append(g.DestName);
        if (g.Origin.Length > 0) sb.Append(" (з ").Append(g.Origin).Append(')');
        if (g.Eta.Length > 0 && g.Phase == Phase.Up) sb.Append(" · на рубежах ~").Append(g.Eta);
        sb.Append(" · ").Append(g.Seen.ToString("HH:mm"));
        return sb.ToString();
    }

    public static IEnumerable<string> Lines(DateTime now, bool strategicOnly = false) =>
        Active.Where(g => !strategicOnly || g.Strategic).OrderByDescending(g => g.Strategic).ThenBy(g => g.First).Select(g => Line(g, now));

    /// state.planes — точка на момент поста + мета й швидкість: рух рахує клієнт (стан не міняється щосекунди).
    public static string Json(DateTime now)
    {
        string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        string E(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        long Ms(DateTime d) => ((DateTimeOffset)d).ToUnixTimeMilliseconds();
        var sb = new StringBuilder("[");
        bool first = true;
        foreach (var g in Active)
        {
            if (g.Pos is not { } p) continue;
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"id\":\"plane:").Append(g.Id).Append("\",\"type\":\"").Append(E(g.Type)).Append('"');
            sb.Append(",\"n\":").Append(g.N).Append(",\"strat\":").Append(g.Strategic ? "true" : "false");
            sb.Append(",\"phase\":\"").Append(PhaseKey(g.Phase)).Append("\",\"phaseText\":\"").Append(E(PhaseText(g))).Append('"');
            sb.Append(",\"where\":\"").Append(E(g.Where)).Append("\",\"origin\":\"").Append(E(g.Origin)).Append('"');
            sb.Append(",\"lat\":").Append(N(p.lat)).Append(",\"lon\":").Append(N(p.lon)).Append(",\"t0\":").Append(Ms(g.PosAt));
            if (g.Dest is { } d && g.Phase is not (Phase.Lines or Phase.Launched or Phase.Landed))
                sb.Append(",\"to\":[").Append(N(d.lat)).Append(',').Append(N(d.lon)).Append("],\"toName\":\"").Append(E(g.DestName)).Append('"');
            sb.Append(",\"kmh\":").Append(N(g.Kmh));
            if (g.HeadingNow is { } h) sb.Append(",\"hdg\":").Append(N(h));
            sb.Append(",\"circling\":").Append(g.Circling || g.Phase == Phase.Lines ? "true" : "false");
            sb.Append(",\"eta\":\"").Append(E(g.Eta)).Append("\",\"weapon\":\"").Append(E(Weapon(g.Type))).Append('"');
            sb.Append(",\"ts\":").Append(Ms(g.Seen)).Append(",\"src\":").Append(g.Srcs.Count);
            sb.Append(",\"near\":").Append(Near(g, now) ? "true" : "false");
            sb.Append(",\"text\":\"").Append(E(Line(g, now))).Append("\"}");
        }
        return sb.Append(']').ToString();
    }

    /// Місце для перевірок полігону («біля Орел»).
    public static (string name, double lat, double lon)? FindPlace(string name)
    {
        for (int i = 0; i < Places.Length; i++)
            if (PlaceRes[i].IsMatch(name)) return (Places[i].name, Places[i].lat, Places[i].lon);
        return null;
    }
}
