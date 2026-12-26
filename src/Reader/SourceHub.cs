using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// ── WarAlarm · Хаб джерел ────────────────────────────────────────────────────
// Усі моніторингові канали з neptun.in.ua/dzherela (82 шт.) в одній системі:
//
//   1. КАТАЛОГ    — рівень довіри кожного каналу (офіційні / розвідка / регіональні
//                   / агрегатори) і його область(і).
//   2. ОЧИСТКА    — прибираємо підписи, рекламу, збори, новини про минулі удари.
//   3. КЛАСИФІКАЦІЯ — ціль / відбій / балістика / вибух / шум.
//   4. РОЗБІР     — ThreatParser з контекстом області каналу + «голі» назви
//                   («Оболонь», «Коцюбинське, Ірпінь») у межах регіону каналу.
//   5. ГЕО        — точний довідник ThreatGeo, далі повний довідник Cities
//                   (~5300 н.п.) з урахуванням відмінків і найближчості до регіону.
//   6. ЗВІРКА     — одна й та сама ціль з різних каналів склеюється в «кластер»;
//                   на карту йде лише ПІДТВЕРДЖЕНЕ:
//                     · офіційні / розвідка — одразу;
//                     · регіональний канал про СВІЙ регіон — одразу (місцеві бачать);
//                     · агрегатор або «чужий» регіон — потрібне 2-ге незалежне джерело.
//   7. СТАТИСТИКА — скільки кожен канал дав, скільки першим, скільки шуму.

public enum SourceTier { Official, Intel, Regional, Aggregator }

public sealed record SourceInfo(string User, SourceTier Tier, string[] Oblasts)
{
    public string Label => Tier switch
    {
        SourceTier.Official => "офіційне",
        SourceTier.Intel => "розвідка",
        SourceTier.Regional => "регіональне",
        _ => "агрегатор",
    };
}

public static class SourceCatalog
{
    static readonly string[] West =
        { "Львівська", "Волинська", "Рівненська", "Тернопільська", "Івано-Франківська", "Закарпатська", "Хмельницька", "Чернівецька" };
    static readonly string[] South = { "Одеська", "Миколаївська", "Херсонська" };
    static readonly string[] North = { "Чернігівська", "Сумська", "Київська" };
    static readonly string[] East = { "Харківська", "Донецька" };

    static SourceInfo R(string u, params string[] obl) => new(u, SourceTier.Regional, obl);
    static SourceInfo A(string u, params string[] obl) => new(u, SourceTier.Aggregator, obl);

    /// Джерела з neptun.in.ua/dzherela, розкладені за рівнем і областю.
    public static readonly Dictionary<string, SourceInfo> All = new(StringComparer.OrdinalIgnoreCase)
    {
        // Офіційні
        ["kpszsu"] = new("kpszsu", SourceTier.Official, Array.Empty<string>()),
        ["UkraineAlarmSignal"] = new("UkraineAlarmSignal", SourceTier.Official, Array.Empty<string>()),
        // Розвідувальні
        ["rozvidkaneba"] = new("rozvidkaneba", SourceTier.Intel, Array.Empty<string>()),
        ["Ukrainian_Intelligence"] = new("Ukrainian_Intelligence", SourceTier.Intel, Array.Empty<string>()),
        // Регіональні спостерігачі
        ["zahidnimonitoring"] = R("zahidnimonitoring", West),
        ["vin_info_ppo"] = R("vin_info_ppo", "Вінницька"),
        ["dnepr_nagladach"] = R("dnepr_nagladach", "Дніпропетровська"),
        ["dnipro_alerts"] = R("dnipro_alerts", "Дніпропетровська"),
        ["Radar_Dnipra"] = R("Radar_Dnipra", "Дніпропетровська"),
        ["nikalert"] = R("nikalert", "Дніпропетровська"), // Нікополь (не Миколаїв!): Марганецька, Покровська ТГ, Мар'ївка
        ["shovnebi"] = R("shovnebi", "Дніпропетровська", "Запорізька"), // «Шо в небі»: Дніпро, Самар, Васильківка, Запоріжжя (30.11: «Кислянка» → Кислиця на Одещині)
        ["kramatorsk_radar"] = R("kramatorsk_radar", "Донецька"),
        ["operatyvnyi_donbas"] = R("operatyvnyi_donbas", "Донецька"),
        ["korostentoday"] = R("korostentoday", "Житомирська"),
        ["eyes_everywhere_ua"] = R("eyes_everywhere_ua", "Запорізька"), // Вільнянськ, Річне, Таврійське
        ["gnilayachereha"] = R("gnilayachereha", "Запорізька"), // Кушугум, Балабине, «Космос» (не Космач у Карпатах)
        ["info_zp"] = R("info_zp", "Запорізька"),
        ["operatyvnohlep"] = R("operatyvnohlep", "Запорізька"),
        ["zaborzp"] = R("zaborzp", "Запорізька"),
        ["Northern_Sich_ukr"] = R("Northern_Sich_ukr", North),
        ["kievinform_ua1"] = R("kievinform_ua1", "Київська"),
        ["kyiv_nebo"] = R("kyiv_nebo", "Київська"),
        ["krop_vanek"] = R("krop_vanek", "Кіровоградська"),
        ["pivden_FPV"] = R("pivden_FPV", South),
        ["korabely_media"] = R("korabely_media", "Миколаївська"),
        ["Shturval_media"] = R("Shturval_media", "Миколаївська"),
        ["odessa_inform"] = R("odessa_inform", "Одеська"),
        ["odessa_knight"] = R("odessa_knight", "Одеська"),
        ["odessaveter"] = R("odessaveter", "Одеська"),
        ["ReniHub"] = R("ReniHub", "Одеська"),
        ["temporis_odesa"] = R("temporis_odesa", "Одеська"),
        ["kremen_sv"] = R("kremen_sv", "Полтавська"),
        ["PoltavaRadar"] = R("PoltavaRadar", "Полтавська"),
        ["PoltavaRanger"] = R("PoltavaRanger", "Полтавська"),
        ["ppopoltavanightfighters"] = R("ppopoltavanightfighters", "Полтавська"),
        ["pivden_varta"] = R("pivden_varta", South),
        ["krolevetsnews"] = R("krolevetsnews", "Сумська"),
        ["rdsprostir"] = R("rdsprostir", "Сумська"),
        ["sumygo"] = R("sumygo", "Сумська"),
        ["sumyregion"] = R("sumyregion", "Сумська"),
        ["svessainfo"] = R("svessainfo", "Сумська"),
        ["cxidua"] = R("cxidua", East),
        ["Karkivw"] = R("Karkivw", "Харківська"),
        ["kharkivlife"] = R("kharkivlife", "Харківська"),
        ["kharkov_media"] = R("kharkov_media", "Харківська"),
        ["kuptg"] = R("kuptg", "Харківська"),
        ["monitor1654"] = R("monitor1654", "Харківська"),
        ["Nablydatel_Dozor"] = R("Nablydatel_Dozor", "Харківська"),
        ["place_kharkiv"] = R("place_kharkiv", "Харківська"),
        ["tlknewsua"] = R("tlknewsua", "Харківська"),
        ["kherson_monitoring"] = R("kherson_monitoring", "Херсонська"),
        ["kherson_non_drone"] = R("kherson_non_drone", "Херсонська"),
        ["cherkasy_nebbo"] = R("cherkasy_nebbo", "Черкаська"),
        ["horizon_of_war_Official"] = R("horizon_of_war_Official", "Чернігівська"),
        ["my_safety_Chernigiv"] = R("my_safety_Chernigiv", "Чернігівська"),
        ["PhantomChe"] = R("PhantomChe", "Чернігівська"),
        ["RadarChernihiv"] = R("RadarChernihiv", "Чернігівська"),
        ["ShahedChernihiv"] = R("ShahedChernihiv", "Чернігівська"),
        ["taktychna_rukavuchkaa"] = R("taktychna_rukavuchkaa", "Чернігівська"),
        ["kyiv_airdef"] = R("kyiv_airdef", "Київська"),
        ["monitoring_kyiv"] = R("monitoring_kyiv", "Київська"),
        ["shahedradar"] = R("shahedradar", "Київська"),
        // Загальнонаціональні агрегатори
        ["eRadarrua"] = A("eRadarrua", "Київська"), // пише райони столиці («Теличка», «Оболонь»)
        ["kudy_letyt"] = A("kudy_letyt"),
        ["monikppy"] = A("monikppy"),
        ["monitor_ukr"] = A("monitor_ukr"),
        ["newspn"] = A("newspn"),
        ["povitryanatrivogaaa"] = A("povitryanatrivogaaa"),
        ["radar_raketaa"] = A("radar_raketaa"),
        ["radar_top_ua"] = A("radar_top_ua"),
        ["raketa_trevoga"] = A("raketa_trevoga"),
        ["sectorv666"] = A("sectorv666"),
        ["totallzrada"] = A("totallzrada"),
        ["tryvoga_chomu"] = A("tryvoga_chomu"),
        ["UkraineRadar_24_7"] = A("UkraineRadar_24_7"),
        ["vanek_nikolaev"] = A("vanek_nikolaev", "Миколаївська"),
        ["veselyy_pivden"] = A("veselyy_pivden", South),
        ["vibuxaviasia"] = A("vibuxaviasia"),
        ["war_monitor"] = A("war_monitor"),
        ["monitoring_zaxid"] = A("monitoring_zaxid", West),
        ["rocket_danger_lviv"] = A("rocket_danger_lviv", "Львівська"),

        // ── Додано 27.11 (пошук + перевірка t.me/s: активні за добу, ≥40% постів про цілі, мало спільних постів
        //    з уже підключеними — тобто незалежні очі, а не копії). Найбільше бракувало заходу й Кіровоградщини.
        // Всеукраїнські зведення «N шахедів курсом на …»:
        ["deraketaua"] = A("deraketaua"),                 // «Де Ракета?» ~155 тис.
        ["mon1tor_ua"] = A("mon1tor_ua"),                 // «ППО радар» ~264 тис.
        ["operinform"] = A("operinform"),                 // «Оперативний інформ» ~135 тис.
        ["PpoUARadar"] = A("PpoUARadar"),                 // «ППО РАДАР 🇺🇦» ~27 тис.
        ["nashe_ppo_monitoring"] = A("nashe_ppo_monitoring"), // «НАШЕ ППО» ~43 тис.
        ["ua_radar_raket"] = A("ua_radar_raket"),         // «Радар ракет» ~35 тис., добре веде захід
        ["monitorwarr"] = A("monitorwarr", "Київська", "Житомирська", "Волинська", "Рівненська"), // «monitoring» ~85 тис.
        // Регіональні:
        ["NochnojDozorKh"] = R("NochnojDozorKh", "Харківська"),      // «Ночной дозор Харьков» ~69 тис.
        ["zlatopil24_7"] = R("zlatopil24_7", "Харківська"),          // Златопіль (Первомайський) і південь області
        ["kropPPY"] = R("kropPPY", "Кіровоградська"),                // «ППУ | Кропивницький» ~38 тис., ~35 постів/год у наліт
        ["Kropuvainfo"] = R("Kropuvainfo", "Кіровоградська"),        // «Кропивницьке небо»
        ["InfoROMen"] = R("InfoROMen", "Сумська"),                   // Ромни й захід Сумщини ~54 тис.
        ["Angry_Pol"] = R("Angry_Pol", "Житомирська"),               // «Злі Полісяни Житомир» ~64 тис.
        ["truexazhitomir"] = R("truexazhitomir", "Житомирська"),     // «Новий реактивний БпЛА на Коростень»
        ["ny_i_dnipro"] = R("ny_i_dnipro", "Дніпропетровська"),      // «НУ І ДНІПРО!» ~292 тис.
        ["truexaternopil"] = R("truexaternopil", "Тернопільська"),
        ["khmlv"] = R("khmlv", "Хмельницька"),                       // «Хмельницький LIVE» ~300 тис.
        ["truexafrankivsk"] = R("truexafrankivsk", "Івано-Франківська"), // «Бурштин, уважно!» ~169 тис.
        ["konkurentinua"] = R("konkurentinua", "Волинська"),         // «Конкурент» (Луцьк і Волинь)
        ["vinnytsiarealll"] = R("vinnytsiarealll", "Вінницька"),     // «Реальна Вінниця» ~353 тис.
    };

    /// Джерела каталогу, на які акаунт Reader НЕ підписаний (перевірка на старті, мінус автопідписані).
    public static volatile string[] Missing = Array.Empty<string>();

    public static SourceInfo? Get(string? user) =>
        user is { Length: > 0 } && All.TryGetValue(user.TrimStart('@'), out var s) ? s : null;

    /// Довіра до повідомлення про місце: 1.0 — підтверджує саме по собі.
    public static double Weight(SourceInfo s, string? placeOblast) => s.Tier switch
    {
        SourceTier.Official => 1.0,
        SourceTier.Intel => 0.9,
        SourceTier.Regional when placeOblast != null && s.Oblasts.Contains(placeOblast, StringComparer.OrdinalIgnoreCase) => 0.85,
        SourceTier.Regional => 0.45,
        _ => 0.5,
    };
}

/// Пошук місця за назвою з поста: відмінки («Борисполем», «Білої Церкви»,
/// «Ірпеня»), апострофи, і вибір серед тезок — найближчого до регіону каналу.
public static class PlaceFinder
{
    const string Vowels = "аеєиіїоуюяь";

    // Розмовні орієнтири моніторів, яких немає в довіднику населених пунктів.
    static readonly (string re, string? name, double lat, double lon)[] Aliases =
    {
        (@"^(?:київське )?(?:водосховищ|море\b)", "Київське водосховище", 50.82, 30.47),
        (@"^столиц|^києв(?:ом|а|у|і)$|^киев(?:ом|а|у|е)?$", "Київ", 50.4547, 30.5238),
        // Місцевий сленг: «Троя» = Троєщина (Київ), «Амур» = Амур-Нижньодніпровський (Дніпро),
        // «Хортицький» = район Запоріжжя.
        (@"^тро[яюєї]\b", "Троєщина", 50.516, 30.605),
        (@"^амур\b", "Амур (Дніпро)", 48.505, 35.085),
        (@"^хортицьк", "Хортицький р-н (Запоріжжя)", 47.820, 35.030),
        // Нема в довіднику — без них «Космос» ставав Космачем у Карпатах, «Лісопарк» — Лиском на
        // Полтавщині (координати — OpenStreetMap). «Космос» = Космічний р-н Запоріжжя.
        (@"^космос\b|^космічн", "Космос (Запоріжжя)", 47.800, 35.210),
        (@"^любицьк", "Любицьке", 47.770, 35.941),
        (@"^терсянк", "Терсянка", 47.885, 35.893),
        (@"^ручаївк", "Ручаївка", 47.879, 34.884),
        (@"^(?:михайло[- ])?лукашев", "Михайло-Лукашеве", 47.958, 35.592),
        (@"^малишівк", "Малишівка", 47.939, 34.992),
        (@"^кринівк", "Кринівка", 47.866, 35.867),
        (@"^заливн", "Заливне", 47.862, 35.893),
        (@"^лісопарк", "Лісопарк (Харків)", 50.058, 36.241),
        // «Новые Дома» = «Нові Будинки» (рос. / укр.): один район, а не дві бандеролі за 3 км (26.11).
        (@"^нов(?:і|ые) (?:будинк|дом)", "Нові Будинки (Харків)", 49.959, 36.332),
        (@"^львов(?:а|у|і|ом)$", "Львів", 49.84, 24.03), // «на Львова» — місто, а не село Львове на Херсонщині
        (@"^канатов", "Канатове", 48.580, 32.376),
        // «Ракети Х-101 підходять до Канева» (5.12 08:29) — ставало Канавами на Полтавщині (за 200 км).
        (@"^кан[еіи]в(?:а|у|і|е|ом)?$|^канев", "Канів", 49.7519, 31.4700),
        // «Кривого Рогу», «Кривому Розі», «Кривим Рогом» — і/о в другому слові скелет не ловить.
        (@"^крив\p{L}* ро[гз]", "Кривий Ріг", 47.9057, 33.3940),
        (@"^шпитьк", "Шпитьки", 50.415, 30.120),
        // Електростанції за назвою (координати — OpenStreetMap). «ТЕЦ-5» є і в Києві, і в
        // Харкові — береться найближча до регіону каналу.
        (@"^т[еэ]ц[- ]?5\b|^видубицьк\w* т[еэ]ц", "ТЕЦ-5 (Київ)", 50.394, 30.568),
        (@"^т[еэ]ц[- ]?5\b", "ТЕЦ-5 (Харків)", 49.971, 36.113),
        (@"^т[еэ]ц[- ]?6\b", "ТЕЦ-6 (Київ)", 50.531, 30.667),
        (@"^т[еэ]ц[- ]?4\b|^дарницьк\w* т[еэ]ц", "Дарницька ТЕЦ (Київ)", 50.448, 30.644),
        (@"^трипільськ\w* т[еэ][сц]", "Трипільська ТЕС", 50.133, 30.751),
        (@"^(?:київськ\w* )?га[еэ]с\b", "Київська ГАЕС", 50.610, 30.488),
        (@"^київськ\w* г[еэ]с\b", "Київська ГЕС", 50.588, 30.511),
        (@"^дніпрог[еэ]с|^днепрог[еэ]с|^дніпровськ\w* г[еэ]с", "ДніпроГЕС", 47.868, 35.086),
        (@"^придніпровськ\w* т[еэ][сц]|^приднепровск\w* т[еэ][сц]", "Придніпровська ТЕС", 48.406, 35.111),
        (@"^зміївськ\w* т[еэ]с|^змиевск\w* т[еэ]с", "Зміївська ТЕС", 49.586, 36.528),
        (@"^(?:зеленодольськ|криворізьк)\w* т[еэ]с", "Криворізька ТЕС", 47.545, 33.660),
        (@"^ладижинськ\w* т[еэ]с", "Ладижинська ТЕС", 48.705, 29.219),
        (@"^бурштинськ\w* т[еэ]с", "Бурштинська ТЕС", 49.211, 24.662),
        (@"^добротвірськ\w* т[еэ]с", "Добротвірська ТЕС", 50.214, 24.376),
        (@"^кременчуцьк\w* г[еэ]с", "Кременчуцька ГЕС", 49.078, 33.251),
        (@"^канівськ\w* г[еэ]с", "Канівська ГЕС", 49.761, 31.473),
        (@"^середньодніпровськ\w* г[еэ]с", "Середньодніпровська ГЕС", 48.548, 34.541),
        (@"^дністровськ\w* г?а?[еэ]с", "Дністровська ГЕС", 48.513, 27.473),
        (@"^тополя[- ]т[еэ]ц", "Сумська ТЕЦ", 50.933, 34.819),
        (@"^придн[іи]?к(?:а|у|ом|і)?\b|^приднепровск\b", "Придніпровськ (Дніпро)", 48.405, 35.110),
        // Райони міст, що монітори кличуть по-свому (координати — OpenStreetMap). «Аеропорт» — той,
        // що найближчий до регіону каналу.
        (@"^(?:павло[- ])?кічкас", "Кічкас (Запоріжжя)", 47.893, 35.140),
        (@"^соц\s?міст|^соцгород", "Соцмісто (Запоріжжя)", 47.862, 35.101),
        (@"^шевч[иі]к", "Шевченківський р-н (Запоріжжя)", 47.846, 35.252),
        // Дніпровський «Шевчік» (15.12 20:27 @Radar_Dnipra «Тополя/Шевчік», «ЮМЗ/Шевчік» під балістикою — не Запоріжжя).
        (@"^шевч[иі]к", "Шевченківський р-н (Дніпро)", 48.468, 35.030),
        (@"^заводи$", "Заводський р-н (Запоріжжя)", 47.901, 35.150),
        (@"^бородок|^бородинськ", "Бородинський (Запоріжжя)", 47.890, 35.065),
        (@"^скворцов", "Скворцова (Запоріжжя)", 47.896, 35.210),
        (@"^а[еэ]ропорт", "Аеропорт (Запоріжжя)", 47.869, 35.312),
        (@"^а[еэ]ропорт", "Аеропорт (Дніпро)", 48.361, 35.097),
        (@"^а[еэ]ропорт", "Аеропорт (Харків)", 49.924, 36.290),
        (@"^а[еэ]ропорт", "Аеропорт (Одеса)", 46.427, 30.677),
        (@"^а[еэ]ропорт", "Аеропорт (Львів)", 49.812, 23.956), // 20.11 06:52 @rocket_danger_lviv — ставило в Запоріжжя
        (@"^юмз\b|^южмаш|^південмаш", "Південмаш (Дніпро)", 48.438, 34.995),
        (@"^корабел", "Корабельний р-н (Миколаїв)", 46.872, 32.028),
        // Мости Києва — 20.11 над ними кружляли шахеди й летіли ракети, монітори писали лише «Північний міст».
        (@"^(?:північн\p{L}*|северн\p{L}*|московськ\p{L}*) м[іо]ст", "Північний міст (Київ)", 50.490, 30.535),
        (@"^(?:південн\p{L}*|южн\p{L}*) м[іо]ст", "Південний міст (Київ)", 50.395, 30.583),
        // Дніпровський Південний міст (14.12 02:49 @Radar_Dnipra «Південний міст») — береться ближчий до каналу.
        (@"^(?:південн\p{L}*|южн\p{L}*) м[іо]ст", "Південний міст (Дніпро)", 48.410, 35.080),
        // Масиви Києва, як їх пишуть монітори (23.12): «На лісовий», «Крилата через Лісовий на Труханів» ставало Лісовим на
        // Кіровоградщині, «Лівобережний масив» — районом Маріуполя, «Борщаг далі», «Протасів яр» не знаходило.
        (@"^лісов(?:ий|ому|им)$|^лісов\p{L}* масив", "Лісовий масив", 50.4725, 30.6311),
        (@"^лівобережн\p{L}*(?: масив\p{L}*)?$", "Лівобережний масив", 50.4554, 30.5897),
        (@"^лівобережн\p{L}*(?: масив\p{L}*)?$", "Лівобережний (Дніпро)", 48.518, 35.075),
        (@"^трухан", "Труханів острів", 50.463, 30.545),
        (@"^борщаг(?:и|ах|ами|івки|івках)?(?: далі)?$", "Борщагівка (Київ)", 50.430, 30.390),
        (@"^березн(?:а|у|и|і|ою)$", "Березна", 51.5782, 31.7874), // «Х-32 на Березну» ставало Березним на Рівненщині
        (@"^острів зміїн|^зміїн", "Острів Зміїний", 45.255, 30.204), // ставало Зміївом на Харківщині
        (@"^протасів", "Протасів Яр (Київ)", 50.423, 30.507),
        (@"^м[іо]ст\p{L}* метро", "Міст Метро (Київ)", 50.443, 30.564),
        // Масиви Львова (OpenStreetMap).
        (@"^левандівк", "Левандівка (Львів)", 49.846, 23.979),
        (@"^підзамч", "Підзамче (Львів)", 49.855, 24.033),
        (@"^привокзальн", "Привокзальна (Львів)", 49.840, 23.995),
        (@"^рясн\p{L}*(?:[- ]2|[- ]руськ)", "Рясне (Львів)", 49.874, 23.901),
        (@"^порт[- ]львів", "Порт-Львів", 49.780, 24.094),
        // Села, яких нема в довіднику, а 20.11 їх називали по кілька разів (OpenStreetMap).
        (@"^кіпт", "Кіпті", 51.057, 31.153),
        (@"^зін[ьк]?ков|^зін[ьк]?ків|^зеньков", "Зіньків", 50.208, 34.367), // «Зінків в укриття» ставало Зінцями під Полтавою
        (@"^хмільниц(?:я|ю|і|ею)$", "Хмільниця", 51.645, 31.174), // не Хмільницький район / Хмільник
        (@"^анис[іо]в", "Анисів", 51.438, 31.356),
        (@"^воловик", "Воловики", 51.672, 32.096),
        (@"^самгород", "Самгородок", 49.534, 28.845),
        (@"^письменн", "Письменне", 48.203, 35.802),
        (@"^вакулов", "Вакулове", 47.898, 33.933),
        (@"^солук", "Солуки", 49.875, 23.854),
        (@"^лапаївк", "Лапаївка", 49.812, 23.908),
        (@"^щир[еі]?ц", "Щирець", 49.647, 23.857),
        (@"^цуман", "Цумань", 50.831, 25.883),
        (@"^лебедівк", "Лебедівка", 50.714, 30.545),
        (@"^чистовод", "Чистоводівка", 49.403, 37.340),
        (@"^гороховатк", "Гороховатка", 49.344, 37.525),
        (@"^феськ", "Феськи", 50.142, 35.953),
        (@"^червоноволодимир", "Червоноволодимирівка", 47.337, 32.044),
        (@"^шир[яа][еє]в", "Ширяєве", 47.384, 30.190),
        (@"^лип'?янк", "Лип'янка", 48.858, 31.502),
    };

    // Голе «ТЕЦ»/«ТЕС»/«ГЕС» — станція МІСТА каналу: «Курс ТЕЦ» у Чернігові, «На ГЕС» у
    // Запоріжжі (ДніпроГЕС) чи Києві (Київська ГЕС). Лише якщо станція ≤ PlantKm від центру
    // області каналу. У Києві й Харкові ТЕЦ кілька — голе «ТЕЦ» там нікуди не ставимо.
    const double PlantKm = 55;
    const string Tec = @"^т[еэ]ц(?:і|ю|и|у)?\b(?![- ]?\d)", Tes = @"^т[еэ]с(?:і|ю|и|у)?\b", Ges = @"^г[еэ]с(?:і|у)?\b";
    static readonly (string re, string name, double lat, double lon)[] Plants =
    {
        (Tec, "Чернігівська ТЕЦ", 51.452, 31.266),
        (Tec, "Херсонська ТЕЦ", 46.676, 32.650),
        (Tec, "Черкаська ТЕЦ", 49.389, 32.065),
        (Tec, "Миколаївська ТЕЦ", 46.951, 31.988),
        (Tec, "Одеська ТЕЦ", 46.504, 30.716),
        (Tec, "Сумська ТЕЦ", 50.933, 34.819),
        (Tec, "Придніпровська ТЕС", 48.406, 35.111),
        (Tes, "Придніпровська ТЕС", 48.406, 35.111),
        (Tes, "Трипільська ТЕС", 50.133, 30.751),
        (Tes, "Зміївська ТЕС", 49.586, 36.528),
        (Tes, "Бурштинська ТЕС", 49.211, 24.662),
        // «ПІВДЕННИЙ!» (23.12 10:54 @kyiv_airdef) — міст у Києві, а не Південне на Херсонщині. Для одеських каналів Південний — місто.
        (@"^південний$", "Південний міст (Київ)", 50.395, 30.583),
        (@"^північний$", "Північний міст (Київ)", 50.490, 30.535),
        (Ges, "Київська ГЕС", 50.588, 30.511),
        (Ges, "ДніпроГЕС", 47.868, 35.086),
        (Ges, "Середньодніпровська ГЕС", 48.548, 34.541),
    };

    /// Орієнтир із [Aliases] (найближчий до регіону, ≤ maxKm), інакше станція з [Plants].
    static (string name, double lat, double lon)? Landmark(string q, string rawLow, IReadOnlyCollection<string> region, double maxKm, Func<(double, double), bool>? ok = null)
    {
        (string name, double lat, double lon)? best = null;
        double bestKm = double.MaxValue;
        foreach (var a in Aliases)
        {
            if (a.name is null || !(Regex.IsMatch(q, a.re) || Regex.IsMatch(rawLow, a.re)) || ok?.Invoke((a.lat, a.lon)) == false) continue;
            var km = RegionKm((a.lat, a.lon), region);
            if (km > maxKm) continue;
            if (km is null) return (a.name, a.lat, a.lon); // без регіону — перший, як і раніше
            if (km < bestKm) { bestKm = km.Value; best = (a.name, a.lat, a.lon); }
        }
        if (best is not null) return best;
        foreach (var p in Plants)
        {
            if (!(Regex.IsMatch(q, p.re) || Regex.IsMatch(rawLow, p.re)) || ok?.Invoke((p.lat, p.lon)) == false) continue;
            if (RegionKm((p.lat, p.lon), region) is { } km && km <= PlantKm && km < bestKm) { bestKm = km; best = (p.name, p.lat, p.lon); }
        }
        return best;
    }

    // Сільські назви повторюються і в Криму (Оріхове, Березовка, Михайловка, Комаровка…), а
    // загрози, які ведуть наші канали, — над підконтрольною територією: кримського тезку не
    // беремо ніколи. Великі міста Криму, названі прямо (Джанкой, Сімферополь), — з курованого.
    internal static bool Crimea(double lat, double lon) => lat < 46.3 && OblastGeo.PolyName(lat, lon) is "Crimea" or "Sevastopol'";

    // Нормовані назви довідника — рахуємо раз (раніше Norm для кожного з ~5300 імен на
    // кожен запит: десятки тисяч Regex на пост на слабкому сервері).
    static readonly string[] CityNorm = Cities.All.Select(c => Norm(c.name)).ToArray();

    /// Назва ОБЛАСТІ замість точки: «Харківщині», «Київщину», «Запорізьку область».
    /// Лише справжні обласні «-щина/-ччина» — раніше відкидалось будь-яке «щин», і
    /// Троєщина (масив Києва) ніколи не потрапляла на карту.
    public static readonly Regex OblastWord = new(
        @"(?:харків|київ|сум|полтав|чернігів|черка|житомир|оде|миколаїв|херсон|дніпропетров|луган|кіровоград|тернопіль|львів|рівнен|франків|слобожан)щин|(?:вінни|доне|хмельни)ччин|област|\bобл\b",
        RegexOptions.IgnoreCase);

    public static string Norm(string s)
    {
        var t = s.ToLowerInvariant().Replace('ʼ', '\'').Replace('’', '\'').Replace('`', '\'').Replace('ё', 'е');
        t = Regex.Replace(t, @"[^a-zа-яіїєґ' \-]", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    // Після перших 2 літер голосні → «*»: «ірпінь»/«ірпеня» → «ір**нь»/«ір**ня»,
    // «київ»/«києвом» → «ки*в»/«ки*в*м» (чергування і/о/е/ї/є у відмінках).
    static string Skel(string w)
    {
        if (w.Length <= 2) return w;
        var sb = new StringBuilder(w[..2]);
        foreach (var ch in w[2..]) sb.Append(Vowels.Contains(ch) ? '*' : ch);
        return sb.ToString();
    }

    // Назва й запит — те саме слово з точністю до відмінкового закінчення
    // («Новоселівка» / «Новоселівку» / «Новоселівці»), а не лише «схожі приголосні».
    static string Core(string w) => Regex.Replace(w, "[аеєиіїоуюяь]+$", "");
    static bool Alternates(char x, char y) =>
        (x, y) is ('к', 'ц') or ('ц', 'к') or ('г', 'з') or ('з', 'г') or ('х', 'с') or ('с', 'х');

    public static bool Literal(string name, string q) => LiteralN(Norm(name), Norm(q));
    static bool LiteralN(string name, string q)
    {
        // Російське «е» на місці українського «є» («Докучаевское» = Докучаєвське) — та сама назва.
        var nw = name.Replace('є', 'е').Split(' ', '-'); var qw = q.Replace('є', 'е').Split(' ', '-');
        if (nw.Length != qw.Length) return false;
        for (int i = 0; i < nw.Length; i++)
        {
            var a = Core(nw[i]); var b = Core(qw[i]);
            if (a.Length < 2) { if (nw[i] != qw[i]) return false; continue; }
            // «Новоселівка/Новоселівці»: основа збігається, у відмінку може змінитись 1 приголосна (к→ц).
            // «Кропивницького», «Кам'янець-Подільського» — прикметник у родовому (основа на -ськ/-цьк + ог/ом/м).
            // Лише справжнє чергування в місцевому відмінку (к/ц, г/з, х/с), а не будь-яка остання
            // приголосна: «Доброволье» ставало Доброводами на Черкащині (28.11 00:28, шахед за 430 км).
            if (a != b && !(a.Length == b.Length && a.Length >= 5 && a[..^1] == b[..^1] && Alternates(a[^1], b[^1]))
                && !(AdjStem(nw[i]) is { Length: >= 5 } sa && sa == AdjStem(qw[i]) && Regex.IsMatch(sa, "[сц]ьк$")))
                return false;
        }
        return true;
    }

    static string AdjStem(string w) => Regex.Replace(w, "(?:ий|ій|ого|ому|им|ім|е|а|ої|ою|у|і)$", "");

    static int Lcp(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length), i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    /// Чи названо місце <paramref name="name"/> у фразі <paramref name="q"/> (з відмінком).
    /// Повертає «якість» збігу (0 — ні).
    public static int Score(string name, string q) => ScoreN(Norm(name), Norm(q));
    static int ScoreN(string name, string q)
    {
        if (name.Length < 3 || q.Length < 3) return 0;
        if (name == q) return 1000;
        var nw = name.Split(' ', '-'); var qw = q.Split(' ', '-');
        if (nw.Length != qw.Length) return 0;
        int total = 0;
        for (int i = 0; i < nw.Length; i++)
        {
            var a = Skel(nw[i]); var b = Skel(qw[i]);
            int l = Lcp(a, b);
            int need = Math.Max(3, a.Length - 2);
            if (a.Length >= 6) need = Math.Max(need, (int)Math.Ceiling(a.Length * 0.7));
            if (l < need || Math.Abs(nw[i].Length - qw[i].Length) > 3) return 0;
            // Назва збіглась не до кінця — у запиті після спільного початку має лишатись лише
            // відмінкове закінчення («Новоселівці»), а не інше слово: «Лісопарк» ≠ «Лісок».
            // Прикметник від назви («Русанівські Сади» ← Русанівка) — теж збіг.
            if (l < a.Length && b.Length - l > 3 && !Regex.IsMatch(b[l..], @"^[сц]\*к")) return 0; // скелет: «ськ» → «с*к»
            // Недозбіг назви — штраф: «Харковом» ближче до «Харків», ніж до «Харківці».
            total += Math.Max(1, l * 10 - Math.Abs(nw[i].Length - qw[i].Length) - 15 * (a.Length - l));
        }
        return total;
    }

    static (double lat, double lon)? Centre(string oblast) =>
        ThreatGeo.ResolveOblast(oblast) is { } c ? (c.lat, c.lon) : null;

    /// Відстань (км) до найближчого центру з областей регіону (або null без регіону).
    public static double? RegionKm((double lat, double lon) p, IReadOnlyCollection<string> oblasts)
    {
        double? best = null;
        foreach (var o in oblasts)
            if (Centre(o) is { } c)
            {
                var d = ThreatGeo.Km(p, c);
                if (best is null || d < best) best = d;
            }
        return best;
    }

    /// Точка в цій області (канонічна назва: «Житомирська»). Контури спрощені, тому рахується
    /// й село за ~15 км від межі.
    public static bool InOblast((double lat, double lon) p, string oblast, double slackKm = 15)
    {
        bool Hit(double lat, double lon)
        {
            var r = OblastGeo.Region(lat, lon);
            return Geo.Canonical(r) == oblast || (oblast == "Київська" && r.StartsWith("Київ"));
        }
        if (Hit(p.lat, p.lon)) return true;
        for (double km = 15; km <= slackKm; km += 15)
            for (int b = 0; b < 360; b += 45)
            {
                double a = b * Math.PI / 180;
                if (Hit(p.lat + km * Math.Cos(a) / 111, p.lon + km * Math.Sin(a) / (111 * Math.Cos(p.lat * Math.PI / 180)))) return true;
            }
        return false;
    }

    /// Назва лише в межах області: «Житомирщина: →Вишневе» — не Вишневе під Києвом.
    public static (string name, double lat, double lon)? FindIn(string raw, string oblast, double slackKm = 15)
    {
        var q = Norm(raw);
        if (q.Length < 3 || (Geo.Canonical(q) is not null && q != "запоріжжя") || OblastWord.IsMatch(q)) return null;
        var one = new[] { oblast };
        var rawLow = raw.Trim().ToLowerInvariant();
        if (Landmark(q, rawLow, one, double.MaxValue, p => InOblast(p, oblast, slackKm)) is { } al) return al;
        if (RaionGeo.Find(q, one) is { } rg && InOblast((rg.lat, rg.lon), oblast, slackKm)) return rg;
        if (ThreatGeo.Resolve(raw) is { } g && Literal(g.name, q) && InOblast((g.lat, g.lon), oblast, slackKm)) return g;
        bool real = CityNorm.Any(c => LiteralN(c, q));
        (string name, double lat, double lon)? best = null;
        double bestKey = double.MinValue;
        for (int i = 0; i < Cities.All.Length; i++)
        {
            int sc = ScoreN(CityNorm[i], q);
            if (sc == 0 || (real && !LiteralN(CityNorm[i], q))) continue;
            if (real && sc < 1000) sc = 900;
            var c = Cities.All[i];
            if (Crimea(c.lat, c.lon)) continue;
            double key = sc * 1000 - i * 0.01;
            if (key > bestKey && InOblast((c.lat, c.lon), oblast, slackKm)) { bestKey = key; best = c; }
        }
        if (best is { } b) ThreatGeo.Learn(b.name, b.lat, b.lon);
        return best;
    }

    static readonly string[] WeaponNorm = new[] { "циркон", "калібр", "кинджал", "онікс", "іскандер", "искандер", "торнадо",
        "смерч", "ураган", "герань", "гербер", "ланцет", "бандерол", "пароді", "кинжал", "калибр" }.Select(Norm).Where(w => w.Length >= 4).ToArray();

    /// Знайти місце. <paramref name="region"/> — області каналу/поста (для тезок і
    /// фільтра «не за 500 км»). <paramref name="maxKm"/> — наскільки далеко від
    /// регіону може бути місце (для «голих» назв суворіше).
    public static (string name, double lat, double lon)? Find(string raw, IReadOnlyCollection<string> region, double maxKm = 220)
    {
        var q = Norm(raw);
        if (q.Length < 3) return null;
        // Назва зброї — не село: «ракетами Іскандер-М/Циркон» → «Циркуни» під Харковом (17.11 13:25,
        // хибна тривога «Балістика ~10 км» з денного звіту ПС).
        if (WeaponNorm.Any(w => q.StartsWith(w, StringComparison.Ordinal))) return null;
        // Область замість міста («маневрує на Харківщині») — це не точка. Крім «Запоріжжя»:
        // монітори так кличуть МІСТО («На Запоріжжя»), а не область.
        if (Geo.Canonical(q) is not null && q != "запоріжжя" || OblastWord.IsMatch(q)) return null;
        // «Херсонський район» (офіційні районні тривоги: «дронова загроза») → центр району.
        if (RaionGeo.Find(q, region) is { } rg) return rg;
        // Норма прибирає цифри («ТЕЦ-6» → «тец-»), тож орієнтири звіряємо й із сирим текстом.
        var rawLow = raw.Trim().ToLowerInvariant();
        // Орієнтир — лише якщо він у регіоні каналу (сільські назви повторюються по країні).
        if (Landmark(q, rawLow, region, maxKm) is { } al) return al;

        // 1) Курований довідник (райони міст, ключові н.п.). Він ловить і префікс фрази
        //    («Гайсин прощається…» → Гайсин), тож перевіряємо, що назва — вся фраза.
        (string name, double lat, double lon)? cur = null;
        int curScore = 0;
        if (ThreatGeo.Resolve(raw) is { } g && Score(g.name, q) is > 0 and var gs && !(Crimea(g.lat, g.lon) && !Literal(g.name, q)))
        {
            var near = RegionKm((g.lat, g.lon), region);
            if (near is null || near <= maxKm) { cur = g; curScore = gs; }
        }

        // Назва СПРАВЖНЯ (є такий н.п. хоч десь) — тоді «схоже за приголосними» інше село не
        // підставляємо: «Новоселівка» ≠ «Новосілки» (а то Новоселівка з Чернігівщини ставала
        // Новосілками під Києвом і вмикала київську тривогу). Краще «місце не знайдено».
        bool real = CityNorm.Any(c => LiteralN(c, q));
        if (real && cur is { } c0 && !Literal(c0.name, q)) { cur = null; curScore = 0; }

        // 2) Повний довідник: усі збіги, найкращий за (якість, близькість до регіону, розмір).
        (string name, double lat, double lon)? best = null;
        double bestKey = double.MinValue;
        for (int i = 0; i < Cities.All.Length; i++)
        {
            var c = Cities.All[i];
            int sc = ScoreN(CityNorm[i], q);
            if (sc == 0 || Crimea(c.lat, c.lon)) continue;
            if (real && !LiteralN(CityNorm[i], q)) continue;
            // Обидві назви — та сама форма запиту («Кременчука»: Кременчук і Кременчуки; «Кропивницького»:
            // Кропивницький і Кропивницьке) — скелет тут не суддя, вирішують регіон і розмір.
            if (real && sc < 1000) sc = 900;
            var km = RegionKm((c.lat, c.lon), region);
            if (km is { } k && k > maxKm) continue;
            if (km is null && sc < 1000 && q.Length < 5) continue; // без регіону — лише впевнені
            // Список відсортовано від великих до малих: i — «розмір». Близькість важить
            // більше, ніж розмір, коли регіон відомий.
            double key = sc * 1000 - (km ?? 0) * 8 - i * 0.01;
            if (key > bestKey) { bestKey = key; best = c; }
        }
        // Курований виграє, якщо збіг не гірший («Оболонь»); інакше точніший з повного
        // («на Миколаївку» → Миколаївка, а не Миколаїв).
        if (cur is { } cv && (best is null || curScore >= Score(best.Value.name, q))) return cv;
        // Орієнтир із [Aliases] далеко від регіону каналу — все одно краще, ніж схоже село поруч: миколаївський
        // канал «баллистика на Канев» (5.12 08:28) ставав селом Каниж на Кіровоградщині.
        if ((best is null || !Literal(best.Value.name, q)) && Landmark(q, rawLow, Array.Empty<string>(), double.MaxValue) is { } far
            && Aliases.Any(a => a.name == far.name)) return far;
        if (best is { } b) ThreatGeo.Learn(b.name, b.lat, b.lon);
        return best;
    }

    /// Назва без тезок по всій країні (усі однойменні н.п. в межах 40 км) — тоді її можна
    /// ставити й без регіону каналу: «курсом на Єзупіль» від київського агрегатора.
    /// Є такий населений пункт (точна назва з урахуванням відмінка).
    /// Для назв з малої — лише точний збіг без відмінків: «високо» ≠ Високе, «далі» ≠ Далі.
    public static bool IsRealName(string raw) { var q = Norm(raw); return q.Length >= 5 && CityNorm.Any(c => c == q); }

    public static (string name, double lat, double lon)? Unique(string raw)
    {
        var q = Norm(raw);
        if (q.Length < 4 || Geo.Canonical(q) is not null && q != "запоріжжя" || OblastWord.IsMatch(q)) return null;
        var hits = new List<int>();
        for (int i = 0; i < CityNorm.Length; i++)
            if (LiteralN(CityNorm[i], q) && !Crimea(Cities.All[i].lat, Cities.All[i].lon)) hits.Add(i);
        if (hits.Count == 0) return null;
        var f = Cities.All[hits[0]];
        if (hits.Any(i => ThreatGeo.Km((Cities.All[i].lat, Cities.All[i].lon), (f.lat, f.lon)) > 40)) return null;
        ThreatGeo.Learn(f.name, f.lat, f.lon);
        return f;
    }

    /// Скорочена назва з крапкою («Червоногригор. ТГ») — н.п. регіону, що з неї починається.
    public static (string name, double lat, double lon)? Prefix(string abbr, IReadOnlyCollection<string> region, double maxKm)
    {
        var q = Norm(abbr);
        if (q.Length < 6 || q.Contains(' ') || region.Count == 0) return null;
        (string name, double lat, double lon)? best = null;
        double bestKm = maxKm;
        for (int i = 0; i < CityNorm.Length; i++)
        {
            if (!CityNorm[i].StartsWith(q)) continue;
            var c = Cities.All[i];
            if (Crimea(c.lat, c.lon)) continue;
            if (RegionKm((c.lat, c.lon), region) is { } km && km <= bestKm) { bestKm = km; best = c; }
        }
        return best;
    }
}

/// Що зробив хаб із повідомленням.
public enum HubVerdict { Noise, News, AllClear, Ballistic, Pending, Confirmed, Unplaced, Status }

// Статус без місця («мінус», «кружляє») — про останню ціль цього каналу.
public sealed record HubStatus((double lat, double lon) Pos, string Place, ThreatKind Kind, int Shot, bool Circling, bool Lost = false);

public sealed record HubEvent(ThreatEvent Ev, (double lat, double lon) Pos, string Place, IReadOnlyList<string> Sources, bool Fresh);

public sealed record HubResult(HubVerdict Verdict, IReadOnlyList<HubEvent> Confirmed, string Note, string? ClearOblast = null)
{
    public IReadOnlyList<HubStatus> Statuses { get; init; } = [];
    public bool MissilesDone { get; init; } // «По ракетам мінус»
    public bool ThreatOnly { get; init; }   // «Загроза балістики»: попередження, пуску ще нема
    public bool FullList { get; init; }     // повне зведення-список каналу (див. SourceHub.ListOutdated)
}

public sealed class SourceHub
{
    // ── статистика джерел ────────────────────────────────────────────────────
    public sealed class Stat
    {
        public int Msgs, Noise, News, Threats, Confirmed, First, Unplaced;
        public DateTime Last;
    }
    readonly Dictionary<string, Stat> _stats = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, Stat> Stats => _stats;

    // ── кластери «одна ціль — кілька каналів» ────────────────────────────────
    sealed class Cluster
    {
        public required string Key;
        public required string Place;
        public (double lat, double lon) Pos;
        public ThreatEvent Ev = null!;
        public DateTime First, Last, LastEmit;
        public readonly Dictionary<string, double> Votes = new(StringComparer.OrdinalIgnoreCase);
        public bool Confirmed;
        public int MaxCount = 1;
        public double Score => Votes.Values.OrderByDescending(v => v).Select((v, i) => v / (1 + i * 0.5)).Sum();
    }
    readonly Dictionary<string, Cluster> _clusters = new();
    static readonly TimeSpan Window = TimeSpan.FromMinutes(6);
    static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(15);
    readonly List<(string obl, int sum, DateTime at)> _lists = new();
    DateTime _lastList;
    readonly object _gate = new();
    public int Pending { get { lock (_gate) return _clusters.Values.Count(c => !c.Confirmed); } }

    // Сміття, яке не несе живої загрози: підписи, реклама, збори, новини «після».
    static readonly Regex SigLine = new(
        @"@\w|https?://|t\.me/|підписат|подписат|підпиш|подпиш|надіслати новину|зворотн\p{L}*\s+зв|alerts live|skyops|#реклама|whatsapp|instagram|tiktok|threads|написати нам|чуєте бпла|крам радар|темный рыцарь|tlk map alerts|tlkinst|канал со стримами|^\W*ппо полтава\W*$",
        RegexOptions.IgnoreCase);
    static readonly Regex FooterTail = new(
        @"[\p{So}\p{Cs}️\s]*(?:tlk map alerts|tlkinst|канал со стримами|підпишись|подпишись|підписатися|подписаться|підписатись|надіслати новину|скинуть новость|alerts live|skyops|https?://|t\.me/|✙ розвідка неба|➡підписатися|ну і дніпро\s*\|)",
        RegexOptions.IgnoreCase);
    static readonly Regex Fundraise = new(@"monobank|банк[аи]|картк|донат|збір|зібрали|реквізит|paypal|грн\b", RegexOptions.IgnoreCase);
    static readonly Regex AfterNews = new(
        @"наслідк|момент\s+(?:запуску|пуску|удару|влучання|прильоту)|поранен|загинул|поміран|постраждал|пошкоджен|зруйнов|госпіталізов|ворог (?:атакував|наніс|завдав)|завдали удару|удар по|влучив|влучанн[яю] (?:в|у) |— суспільне|, — \w+|isw|за даними|повідомив|повідомила|уражен|за тиждень|за добу|протягом \d|прогноз погоди|поїзд|результати тижня|ворог здійснив|обстріл"
        // «До цього місто атакували Бандеролі. Кожного дня … скидають на місто десяток КАБів» (21.12 16:44 @sumygo, про Запоріжжя) —
        // розповідь, а не ціль: на карті сумського каналу з'являлись «Бандероль» і «КАБ» над Сумами.
        + @"|(?<!\p{L})атакува(?:ли|в|ла)(?!\p{L})|кожного дня|кожної ночі|щодня|щоночі|каждый день|каждую ночь",
        RegexOptions.IgnoreCase);
    const int MaxPlaceCount = 60;
    // «173 російських безпілотників знищено над Запоріжжям», «тривають бої… просування» — підсумок/фронт, не ціль у повітрі.
    static readonly Regex Summary = new(
        @"\d+\s+(?:\p{L}+\s+){0,2}(?:безпілотник|бпла|дрон|шахед|ракет|ціл)\p{L}*\s+(?:було\s+)?(?:знищен|збит|знешкоджен|уражен|подавлен)|просуван\p{L}*\s+(?:зсу|військ)|тривають\s+бої"
        // Денний звіт ПС: «ЗБИТО/ПОДАВЛЕНО 211 ВОРОЖИХ ЦІЛЕЙ», «У ніч на 17 листопада… противник атакував».
        + @"|(?:збито|знищено|подавлено|збиття)[/\s]+(?:\p{L}+[/\s]+){0,2}\d{2,}\s+(?:\p{L}+\s+){0,2}(?:безпілотник|бпла|дрон|шахед|ракет|ціл)"
        + @"|у\s+ніч\s+на\s+\d+\s+\p{L}+[^.]{0,80}противник\s+атакував|станом\s+на\s+\d{1,2}[:.]\d{2}\s+підтверджено"
        // Підсумок атаки за проміжок: «У проміжку з 20:02 до 20:31: 8 ракет по Києву, 5 ракет по Дніпру» (10.12 20:33,
        // @totallzrada — стало «Ракета ×8 на Київ, на підльоті» вже після вибухів).
        + @"|(?:у|в)\s+проміжк\p{L}*|(?:в|во)\s+промежутк\p{L}*|(?<!\p{L})(?:з|с|від|от)\s+\d{1,2}[:.]\d{2}\s+(?:до|по)\s+\d{1,2}[:.]\d{2}",
        RegexOptions.IgnoreCase);
    // Цитата посадовця, заяви, продовження «попередження на 48 годин», подяки побратимам — новина,
    // а не ціль (11.14: «ракета FREYJA готова, — Зеленський» → «шахед над Борщагівкою»).
    static readonly Regex Quote = new(
        @"[—–]\s*(?:зеленськ|зеленск|сирськ|сырск|умєров|умеров|шмигал|свириденк|буданов|ігнат|игнат|синєгубов|синегубов|федоров|кличк|ткаченк|терехов|лисак|прокопенк)\w*|заяв\w*\s+президент|слів\s+президент|слов\s+президент|продовжено\s+(?:ще\s+)?на\s+\d+\s+(?:годин|доб|дн)|побратим|артилерист",
        RegexOptions.IgnoreCase);
    // Рядок про ціль, якої вже/ще нема: «Ракет на Кривий Ріг не спостерігається», «без ракет на зараз»,
    // «Була ціль на Запоріжжя», «Фіксувалась ціль на Житомирщину, наразі немає», «Зникла над Кушугумом»,
    // «Відпрацювало РСЗВ по Розумівці» — не жива ціль на карті.
    static readonly Regex NotLive = new(
        @"(?<!\p{L})(?:не\s+(?:спостеріга|фіксу|наблюда|фиксиру|видно)\w*|без\s+(?:нов\p{L}*\s+)?(?:ракет|цілей|целей|фіксації)|наразі\s+(?:нема|немає)|(?:нічого|ничего)\s+(?:поки\s+|пока\s+)?(?:нема|немає|нет)|зник\w*|пропал\w*|пропав)(?!\p{L})"
        + @"|^\W*(?:бул[аио]|был[аио]?|фіксувал\w*|фиксировал\w*|відпрацювал\w*|відпрацював|отработал\w*)(?!\p{L})"
        // Прогноз, а не мітка: «Висока ймовірність ракетного удару по Кременчуку! Крилаті вже в повітрі» (11.12 09:14 —
        // ракети ще над Саратовом, а на карті «Ракета на Кременчук»), «Кременчук берем до уваги по ракетам».
        + @"|(?:ймовірн|імовірн|можлив|вероятн|возможн)\w*\s+(?:\p{L}+\s+)?(?:удар|атак)|берем\w*\s+до\s+уваги|берем\w*\s+во\s+внимание|подбайте\s+про\s+укриття\s+заздалегідь",
        RegexOptions.IgnoreCase);
    // «Серед цілей можуть опинитись під ударом: ПС Наливайківка, Вишгородська ГЕС, Канівська ГЕС» (12.12 10:09) —
    // перелік можливих цілей до пусків (усі рядки поста), а бот ставив «Ракета → Канівська ГЕС».
    static readonly Regex TargetList = new(@"(?<!\p{L})(?:якщо|если)\s+(?:\p{L}+\s+){0,2}?(?:підуть|полетять|піде|полетить|пойдут|полетят|пойдет|полетит)(?!\p{L})|серед\s+(?:\p{L}+\s+)?(?:цілей|целей|об.єкт\p{L}*|объект\p{L}*)|(?:можуть|могут)\s+(?:\p{L}+\s+)?(?:стати|опинит\p{L}*|бути|стать|оказать\p{L}*)\s+(?:\p{L}+\s+)?(?:ціл|цел|під\s+удар|под\s+удар)|(?:можлив|возможн|ймовірн)\p{L}*\s+цілями|(?:возможн|можлив)\p{L}*\s+целями", RegexOptions.IgnoreCase);
    // Частина фрази саме про це місце: «1 на Дніпро, інший не фіксується» — Дніпро живий;
    // «Ця зникла, а біля Софіївки з'явилась» — Софіївка жива; «Ракет на Кривий Ріг не спостерігається» — ні.
    static readonly Regex Clause = new(@"[,;.!]|\s(?:але|а|ще|інш\w*|друг\w*|трет\w*|потім)\s", RegexOptions.IgnoreCase);
    static bool NotLiveAbout(string raw, string? city)
    {
        if (!NotLive.IsMatch(raw)) return false;
        if (city is not { Length: >= 3 }) return true;
        var stem = city[..Math.Min(5, city.Length)];
        foreach (var part in Clause.Split(raw))
            if (part.Contains(stem, StringComparison.OrdinalIgnoreCase)) return NotLive.IsMatch(part.Trim());
        return false;
    }
    // «Повний пакет 8 ракет прийшов в районі ТЕЦ-4», «Було 8 балістичних ракет» — звіт після удару, а не ціль
    // (25.11: нова група «Балістика ×8» на карті вже після вибухів).
    static readonly Regex Impact = new(@"момент\s+(?:удар|влуч|прильот|прилет|вибух|прольот|пролет|збитт|збиття|сбити|падін)|удар(?:и|ів|ом|ами)? по|приліт|прилет|влучанн|(?<!\p{L})влучил[аио](?!\p{L})|(?<!\p{L})влучив(?!\p{L})|загибл|загинул|поранен|за попередньою інформацією|—\s*терехов"
        + @"|(?<!\p{L})прийш(?:ов|ла|ли)\s+(?:в|у|на|по)(?!\p{L})|(?<!\p{L})було\s+(?:~|близько\s+|щонайменше\s+|до\s+)?\d+(?:-\d+)?\s*(?:х\s*)?(?:балістичн|ракет)", RegexOptions.IgnoreCase);
    static readonly Regex CalmSeg = new(
        @"(?<!\p{L})(?:чисто|загроз\p{L}*\s+(?:\p{L}+\s+){0,3}?(?:немає|нема|нет)|(?:немає|нема|нет)\s+(?:\p{L}+\s+)?загроз\p{L}*"
        + @"|не\s+фікс\p{L}*|не\s+фиксир\p{L}*|перестал\p{L}*\s+фиксир\p{L}*|перестав\p{L}*\s+фікс\p{L}*|зник\p{L}*\s+з\s+радар\p{L}*|пропал\p{L}*\s+с\s+радар\p{L}*"
        // «Наче все біля Києва», «Схоже все», «Вроде всё» (28.11 16:58: стало «Шахед ×2 Київ») — ціль скінчилась.
        + @"|^\W*(?:наче|схоже|здається|ніби|начебто|вроде|похоже|кажется)\s+(?:все|усе|всё)(?:\s+(?:біля|над|у|в|по|около|возле)\s+[\p{L}'ʼ’\-]+)?\W*$)(?!\p{L})",
        RegexOptions.IgnoreCase);
    static readonly Regex NotFixed = new(@"не\s+фікс|не\s+фиксир|перестал\p{L}*\s+фиксир|перестав\p{L}*\s+фікс|зник\p{L}*\s+з\s+радар|пропал\p{L}*\s+с\s+радар", RegexOptions.IgnoreCase);

    static readonly Regex Clear = new(
        @"^(?:✅|⚪️|❎|🟢)?\s*(?:відбій|отбой)|(?:область|київ|харків|місто|небо)\s*[—:-]?\s*чисто|(?:наразі|зараз|поки|поки що|пока|сейчас)\s+(?:все\s+|усе\s+|всё\s+)?чисто|(?:в|у)\s+області\s+(?:все\s+)?чисто|локаційно чисто|^\W*\p{L}+(?:щина|ччина)\s*[—:-]\s*чисто|над \w+ наразі чисто|^чисто\b|^[А-ЯІЇЄҐ][\w'ʼ’-]*\s+чисто\W*$|\s[—–-]\s*чисто\W*$",
        RegexOptions.IgnoreCase);
    // Відбій по району/громаді («🟢 Конотопський р-н ⏎ Відбій повітряної тривоги», «Чугуївський район
    // - відбій») — не ціль у центрі району і не відбій по всій області каналу.
    static readonly Regex ClearWord = new(@"\b(?:відбій|отбой)\b", RegexOptions.IgnoreCase);
    static readonly Regex RaionWord = new(@"р-н|район|громад|\bтг\b", RegexOptions.IgnoreCase);
    // Районна «дронова загроза» («🟡 Корюківський район — повітряна тривога, жовтий рівень: Дронова
    // загроза», «🟡 Миколаївський район - Дронова загроза») — ФПВ біля центру району.
    static readonly Regex RaionDrone = new(
        @"(?m)^\W*([\p{L}'ʼ’-]+\s+(?:район|р-н))\b[^\n]*?дронова загроза", RegexOptions.IgnoreCase);
    // Офіційні оголошення загроз і рівнів тривоги («🛸 Вишгород (Київська обл.) ⏎ Загроза
    // застосування БПЛА», «Ракетна загроза (червоний рівень)», «Желтый уровень тревоги ⏎ • Березовский
    // район») — це тривоги, а не ціль у точці; вони й так є з офіційного API.
    static readonly Regex AlertNotice = new(
        @"загроза застосування|ракетна загроза|(?:рівень|уровень)\s+(?:тривоги|тревоги)|(?:жовтий|червоний|желтый|красный)\s+(?:рівень|уровень)",
        RegexOptions.IgnoreCase);
    // + «В быдлогороде ракетная опасность. Может работать пэвэо или пуск ракет по Харьковской области» (16.12 02:15 @Nablydatel_Dozor):
    // ракетна небезпека в Бєлгороді — не ракета над Харківщиною (на карті стояла «Ракета → Харківщина (обл.)»).
    static readonly Regex EntryForecast = new(@"(?:очіку\p{L}*|ожида\p{L}*)\s+(?:\p{L}+\s+){0,2}?(?:входженн|вход|заход|залет|залёт)\p{L}*[^.!?\n]*[.!?]?", RegexOptions.IgnoreCase);
    static readonly Regex MissileThreatOnly = new(
        @"ракетн\p{L}*\s+(?:опасн|небезпек)|(?:можлив|возможн|ймовірн|вероятн)\p{L}*\s+(?:повторн\p{L}*\s+)?пуск\p{L}*\s+(?:ракет|кр(?!\p{L})|х-?\s?\d{2})|(?:загроз|угроз)\p{L}*\s+(?:пуск\p{L}*\s+|застосуванн\p{L}*\s+|применени\p{L}*\s+)?(?:(?:крилат|крылат|керован|управляем|авіаційн|авиационн)\p{L}*\s+)?(?:ракет|кр(?!\p{L})|х-?\s?\d{2})",
        RegexOptions.IgnoreCase);
    static readonly Regex MissileFlight = new(
        @"курс|лет[иі]т|летять|летят|напрям|сторону|бік|проліт|пролет|фіксу|фиксир|над\s|біля|возле|повз|мимо|(?<!\p{L})(?:на|в|у)\s+(?-i:\p{Lu})(?!\p{L}*(?:город|області|области|обл\b))|пуск(?:и|ів)?\s+(?:з|с|із)\s|зафіксовано пуск|виявлено пуск",
        RegexOptions.IgnoreCase);
    static readonly Regex AlarmOnly = new(@"повітряна тривога|воздушная тревога|оголошена .*тривога|^\W*тривога\W*$|загроза (?:шахедів|бпла|реактивних)", RegexOptions.IgnoreCase);
    // Балістика: «балістика», рос. «баллистика/балистика», сленг «бали», «Іскандер», «швидкісна
    // (ціль) на Харків», офіційне «загроза застосування високошвидкісних цілей». Але не
    // «швидкісні шахеди» (то реактивні дрони).
    static readonly Regex Ballistic = new(
        @"балісти|баллист|балист|іскандер|искандер|(?<!\p{L})бали(?!\p{L})|високошвидкісн|высокоскоростн|(?<!\p{L})(?:швидк|скоростн)\w*\s+(?:ціл|цел)|(?<!\p{L})швидкісн\w*\s+(?:на|в|у|курс)\s",
        RegexOptions.IgnoreCase);
    static readonly Regex NotBallistic = new(@"шахед|бпла|дрон|реактив|мопед|балалайк|турб|шаболд", RegexOptions.IgnoreCase);
    // Явно крилата ракета — не перекласифікуємо в балістику навіть одразу після «загрози балістики».
    static readonly Regex Cruise = new(@"крилат|крылат|калібр|калибр|бандерол|філін|филин|х-?101|х-?55|х-?59|х-?69|х-?22|х-?32|циркон|онікс|оникс|(?<!(?:на|в|у|до|над|біля|повз|під|через|від|з)\s+)(?<!\p{L})КР(?!\p{L})(?!\.?\s*Р[іиоІИО]г)(?!(?<=(?:^|\n)\W*КР)\s*:)", RegexOptions.IgnoreCase);
    static readonly Regex Weather = new(@"(?<!\p{L})(?:ГМЦ|укргідрометцентр\p{L}*|гідрометцентр\p{L}*|гидрометцентр\p{L}*|синоптик\p{L}*)(?!\p{L})|(?:пориви|порывы)\s+(?:\p{L}+-?\p{L}*\s+)?(?:вітру|ветра)|рівень\s+небезпечності", RegexOptions.IgnoreCase);
    static readonly Regex CruiseHead = new(@"^\W*(?:по\s+)?(?:КР|калібр\p{L}*|крилат\p{L}*(?:\s+ракет\p{L}*)?)[ \t]*:?[ \t]*\n", RegexOptions.IgnoreCase);
    static readonly Regex Kh22Name = new(@"(?<!\p{L})[хx]-?\s?(?:22|32)(?:\s*/\s*(?:22|32))?(?!\d)", RegexOptions.IgnoreCase);
    static readonly Regex HyperName = new(@"циркон|онікс|оникс", RegexOptions.IgnoreCase);
    // «Ростов» (7.10 03:16 @krolevetsnews серед «запуски Цирконів») — звідки пускають, а не ракета, що повзе з кордону.
    static readonly Regex RfSite = new(@"^(?:ростов|таганрог|мілл[еє]рово|миллерово|курськ|курск|брянськ|брянск|воронеж|б[єе]лгород|орел|орёл|липецьк|липецк|смоленськ|смоленск|каспутін\s+яр)\p{L}{0,3}\W*$", RegexOptions.IgnoreCase);
    static readonly Regex RuOblAdj = new(@"^(Киев|Чернигов|Сум|Харьков|Полтав|Черкас|Житомир|Винниц|Одес|Николаев|Херсон|Запорож|Днепропетров|Кировоград)с?к(?:ой|ую|ая)(?:\s*/[^\n]*)?(?:\s+обл\p{L}*)?\W*$", RegexOptions.IgnoreCase);
    static readonly Dictionary<string, string> RuObl = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Киев"] = "Київщину", ["Чернигов"] = "Чернігівщину", ["Сум"] = "Сумщину", ["Харьков"] = "Харківщину", ["Полтав"] = "Полтавщину",
        ["Черкас"] = "Черкащину", ["Житомир"] = "Житомирщину", ["Винниц"] = "Вінниччину", ["Одес"] = "Одещину", ["Николаев"] = "Миколаївщину",
        ["Херсон"] = "Херсонщину", ["Запорож"] = "Запорізьку область", ["Днепропетров"] = "Дніпропетровщину", ["Кировоград"] = "Кіровоградщину",
    };
    // Офіційне: «🚀 Харків (Харківська обл.) ⏎ Загроза застосування високошвидкісних цілей» — ціль = місто.
    static readonly Regex OfficialFast = new(
        @"^\W*(?<place>[^\n(]{3,40}?)\s*(?:\((?<obl>[^)]*)\))?\s*\n\s*загроза застосування (?:високошвидкісних|балістичн)", RegexOptions.IgnoreCase);
    static readonly Regex Memorial = new(@"прощаєт|прощаєм|з героєм|навіки в строю|вічна пам|загинув|загинула|співчутт", RegexOptions.IgnoreCase);
    // Подяки за донати, поради «уникати районів», зведення «мапа тривог», «повідомлення від читачів».
    static readonly Regex Chatter = new(
        // «Дніпрята, всі цілі? Відпишіть в коментах», «Дніпрята, стан справ?» (15.12 20:29–20:32 @veselyy_pivden) — питання
        // до читачів, а не ціль (ставало балістикою на село Дніпряни на Херсонщині).
        @"відпиш\p{L}*\s+(?:в|у)\s+комент|(?<!\p{L})буду\s+(?:занят|зайнят|відсутн|отсутств|офлайн|оффлайн)|не\s+(?:игнорир|ігнору)\p{L}*\s+тревог|(?:ніяк|не\s*як|никак|жодн)\p{L}*\s+(?:реактив|шахед|ракет|дрон|бпла|ціл|цел)\p{L}*\s+(?:на|в|у|над)\s+[^\n]{2,30}?\s+(?:немає|нема|нет)(?!\p{L})|людей не лякайте|не лякайте людей|не\s+ігнор\p{L}*\s+тривог|стан справ\?|як\s+ви\s+там\s*\?|(?<!\p{L})ви\s+як\s*\?|(?<!\p{L})\p{Lu}\p{L}+(?:ята|ичі|чани)\s*,\s*(?:ви\s+)?(?:як|всі|усі|що|стан)|донат|дякую за підтримк|загрози не станов|не становить загроз|рекоменд\w*\s+(?:тимчасово\s+)?уника|мапа тривог|карта (?:повітряних )?тривог|сообщение от читател|цитируем текст",
        RegexOptions.IgnoreCase);
    static readonly Regex OrdinalRockets = new(@"(?<![\d:.,])\d{1,2}(?:-?(?:та|а|я|ша|га|ма))?(?:\s*(?:,|і|й|та|и)\s*\d{1,2}(?:-?(?:та|а|я|ша|га|ма))?)*(?<=-?(?:та|а|я|ша|га|ма))\s+(?<w>(?:ракет|балісти|ціл)\p{L}*)", RegexOptions.IgnoreCase);
    // «вже до 30 ракет на Київ лише пустили», «30 ракет вже атакували Київ !», «За 45 хвилин … застосували ~25 ракет» (22.12 23:44–23:54)
    // — підсумок від 10 ракет, а не ×30 на карті.
    static readonly Regex RocketTally = new(@"(?<!\d)[1-9]\d\s+(?:\p{L}+\s+)?ракет[^\n]*(?:пустили|атакува(?:ли|ло|в)|атакова(?:ли|ло)|за\s+(?:останн|последн|\d+\s*(?:хв|мин)|пів|пол))|за\s+(?:останн\p{L}*\s+)?(?:\d+\s+(?:хв|мин)|пів\s?годин|пол\s?час)[^\n]*[1-9]\d\s+(?:\p{L}+\s+)?ракет|" +

        @"(?:загалом|всього|усього|разом)\s+(?:\p{L}+\s+){0,3}?(?:було\s+)?(?:випущен|застосован|запущен|скерован|збит|знищен)\p{L}*"
        + @"|(?<!\p{L})було\s+(?:випущено|застосовано|запущено|скеровано)|(?<!\p{L})(?:скерували|випустили|застосували)(?!\p{L})|(?<!\p{L})(?:скерував|випустив|застосував)(?!\p{L})[^\n]*(?:атак|\d)|\d\s*\p{L}*\s*(?:\p{L}+\s+){0,4}(?:скерував|випустив|застосував)(?!\p{L})|(?:ракет|балісти)[^\n]*за\s+(?:цю|всю|усю)\s+(?:атаку|ніч)"
        + @"|(?:загалом|всього|усього)\s+(?:близько|понад|до|щонайменше)?\s*\d+\s+(?:крилат|балісти|ракет)",
        RegexOptions.IgnoreCase);
    static readonly Regex Rollup = new(
        @"(?=.*\d)(?=.*(?:щин|област))(?:^\W*(?:загалом(?!\p{L})|через\s.*(?:хмара|щонайменше))|(?<!\p{L})загалом\s+(?:близько|щонайменше|понад|\d))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);
    // Тип із самого рядка, коли парсер дав лише «ціль»: «Ситуация по реактивным: 1 курсом на …».
    static readonly Regex DroneWord = new(@"реактив|шахед|шохєд|(?<!\p{L})звич|шаболд|бпла|дрон|мопед|балалайк|турб|косилк|ударн", RegexOptions.IgnoreCase);
    // Ракети/КАБ/балістика названі в тексті поста — тоді спадок «дрон» із заголовка не застосовуємо.
    static readonly Regex RocketWord = new(@"ракет|бандерол|(?<!\p{L})каб|крилат|баліст|швидкісн|іскандер|калібр|кинджал|(?<!\p{L})х-\d|рсзв|(?<!\p{L})ціль|(?<!\p{L})цель", RegexOptions.IgnoreCase);
    static bool ManyPlaces(List<ThreatEvent> events) => events.Count >= 3 && events.Sum(e => Math.Max(1, e.Count)) >= 8;

    // «Далі/Далее Мерефа» — продовження руху. КАБ не «летить далі»: це дрон або ракета.
    static readonly Regex Continue = new(@"^\W*(?:(?:і|и|та|а)\s+)?(?:далі|далее|дальше|потім|потом|знову|опять|снова|продовжує|продолжает)\b", RegexOptions.IgnoreCase);

    // Останній тип цілі по каналу: «Оболонь» після «реактивні на Київ» — теж реактивний.
    // Окремо — останній дрон/ракета: після «КАБ на Вовчанськ» рядок «Далее Мерефа» — це шахед,
    // що летів до того, а не КАБ (раніше десятки «КАБів» висіли над містом).
    readonly Dictionary<string, (ThreatKind kind, string? extra, DateTime at)> _ctx = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (ThreatKind kind, string? extra, DateTime at)> _ctxAir = new(StringComparer.OrdinalIgnoreCase);
    // Остання згадка дрона каналом: «Далі на Нову Водолагу» після «Ракета на місто» — це шахед, за яким канал стежив.
    readonly Dictionary<string, DateTime> _ctxDrone = new(StringComparer.OrdinalIgnoreCase);

    // Остання «загроза балістики» (будь-який канал) і звідки: «Ракета на Харків» за хвилину
    // після «балістика з Бєлгорода» — це та сама балістика, а не крилата, що летить на Київ.
    DateTime _ballAt = DateTime.MinValue;
    // Де щойно (≤10 хв) була названа крилата / бандероль: «Бандероль на Чугуїв» (14.10 05:31) не заважає «РАКЕТА курсом на Киев»
    // серед балістики бути балістикою.
    readonly List<((double lat, double lon) pos, DateTime at)> _cruisePts = new();
    // Пости каналів про крилаті (дослівно): коли вперше й востаннє.
    readonly Dictionary<string, (DateTime first, DateTime last)> _cruiseSaid = new();
    // Контекст «ракети» каналу своєї області — лише поруч із ракетою, про яку писав він чи інші. «Х-101 над Чернігівщиною», а далі
    // «Цей в бік Купріянівки», «На Новооленівку» запорізького каналу — реактивні шахеди, яких він вів до того (23.12 10:52).
    // Без слова «ціль»: «Невстановлена ціль біля Нововоронцовки» нікопольського каналу під час атаки на Київ — не Х-22 (23.12 11:23).
    static readonly Regex RocketSaid = new(@"ракет|бандерол|крилат|крылат|баліст|баллист|швидкісн|скоростн|іскандер|калібр|кинджал|циркон|(?<!\p{L})[хx]-?\s?\d|рсзв|(?<!\p{L})кр(?!\p{L})(?!\.?\s*р[іио]г)", RegexOptions.IgnoreCase);
    bool RocketCtxFar(SourceInfo src, (double lat, double lon) pos, DateTime at)
    {
        if (src.Tier != SourceTier.Regional || src.Oblasts.Length is 0 or > 2 || !src.Oblasts.Any(o => PlaceFinder.InOblast(pos, o, 45))) return false;
        if (_lastPlaced.TryGetValue(src.User, out var lp) && lp.kind is ThreatKind.Missile or ThreatKind.Ballistic && at - lp.at <= TimeSpan.FromMinutes(10)
            && ThreatGeo.Km(lp.pos, pos) <= 200) return false;
        // «20 ракет на Київ», а далі «1 Ставкове ⏎ 1 Більськ» полтавського каналу — дрони його області («Шах Опішня», «1 біля Котельви»
        // за 5 хв до того), хоч крилаті й летять за 150 км (23.12 11:03 @PoltavaRanger).
        double km = lp.kind == ThreatKind.Missile && at - lp.at <= TimeSpan.FromMinutes(10) ? 120
                  : _ctxDrone.TryGetValue(src.User, out var dr) && at - dr <= TimeSpan.FromMinutes(10) ? 80 : 200;
        return !_cruisePts.Any(c => at - c.at <= TimeSpan.FromMinutes(10) && ThreatGeo.Km(c.pos, pos) <= km) && !BallNear(pos, at, km);
    }
    bool CruiseNear((double lat, double lon)? pos, DateTime at)
    {
        _cruisePts.RemoveAll(c => at - c.at > TimeSpan.FromMinutes(10));
        return _cruisePts.Count > 0 && (pos is not { } p || _cruisePts.Any(c => ThreatGeo.Km(c.pos, p) <= 200));
    }
    // Де й коли монітори писали про пуски Х-59/Х-69/Х-31 (тактична авіація): «швидкісна ціль» поруч — це вони.
    readonly List<((double lat, double lon) pos, DateTime at)> _x59 = new();
    static readonly Regex TacticalMissile = new(@"(?<!\p{L})[хx]\s*-?\s*(?:59|69|31|35)(?!\d)", RegexOptions.IgnoreCase);
    // Балістику названо прямо (а не лише «швидкісна ціль»).
    static readonly Regex BallExplicit = new(@"балісти|баллист|балист|іскандер|искандер|(?<!\p{L})бали(?!\p{L})|кн-?23|с-?300|с-?400|кинджал|кинжал", RegexOptions.IgnoreCase);
    bool X59Near(string? city, DateTime at)
    {
        _x59.RemoveAll(x => at - x.at > TimeSpan.FromMinutes(20));
        return city is not null && _x59.Count > 0 && ThreatGeo.Resolve(city) is { } g && _x59.Any(x => ThreatGeo.Km(x.pos, (g.lat, g.lon)) <= 150);
    }
    string? _ballFrom;
    // Коли КОЖЕН канал востаннє писав про балістику: «Дніпро!» через пів хвилини після «Загроза балістики (таганрог)»
    // того ж каналу — це вона, а не шахед із контексту годину тому (15.12 20:25 @gnilayachereha: «Шахед» над Дніпром).
    readonly Dictionary<string, DateTime> _ballCh = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _ballThreatCh = new(StringComparer.OrdinalIgnoreCase);
    // Куди щойно летіла балістика («Балістика на Павлоград»): контекст діє лише поруч — у Запоріжжі 15.12 21:25/21:52–21:56
    // кружляли реактивні шахеди, поки балістика йшла на Київ і Павлоград.
    readonly List<((double lat, double lon) pos, DateTime at)> _ballPts = new();
    bool BallNear((double lat, double lon) pos, DateTime at, double km)
        => _ballPts.Exists(b => at - b.at < TimeSpan.FromMinutes(4) && at >= b.at && ThreatGeo.Km(b.pos, pos) <= km);
    static readonly Regex TargetWord = new(@"(?<!\p{L})(?:ціл|цел)\p{L}*", RegexOptions.IgnoreCase);

    // Перемир'я 24–25.12: «над Києвом різдвяна зоря з'явиться о 16:02», «Браконьєр застрелив лося на Житомирщині», «1765 день війни —
    // ще один день до Перемоги» ставали «Ціллю» над Києвом, Житомирщиною й селом Перемога: є «над/на + місце», а типу нема.
    static readonly Regex NewsWord = new(@"різдв|рождеств|святвеч|новорічн|новогодн|(?<!\p{L})(?:зірк|зор[яіею]|зорян|куть?[яіею]|щедрик|санта|ялинк)\p{L}*|день\s+війни|перемир|перемоги(?!\p{L})|мапи\s+deep|deepstate|інфільтрац|штурм\p{L}*\s+(?:противник|ворог|росі)|добр\p{L}*\s+(?:\p{L}+\s+)?(?:ранку|ранок|дня|день|вечора|вечір)", RegexOptions.IgnoreCase);
    static readonly Regex LiveWord = new(@"(?<!\p{L})(?:ціл|цел[иьяе]|реак|шах|бпла|дрон|мопед|балалайк|турб|косилк|ударн|ракет|каб|балі?ст|баллист|швидк|крилат|крылат|fpv|фпв|молн|ланцет|зал[аиу](?!\p{L})|орлан|supercam|розвід|развед|борт|літак|самол|пуск|вибух|взрыв|загроз|угроз|тривог|тревог|відбій|отбой|чисто|увага|уваж|вниман|обереж|осторож|укрит|безпечн|курс|вектор|конус|напрям|направл|далі|дал[еь]|прол|прям|летить|летят|летит|летіл|леті|лете|доле|поле|зале|залі|захо|зайш|вход|вхід|кружля|круж|коло|маневр|доверт|заверт|підверт|розвер|разверн|рух|підл|подл|перел|повз|мимо|через|гуд|гул|чут|чує|слыш|бачу|видно|мінус|минус|збит|сбит|ппо|пво|висот|высот|низьк|низк|спуск|пікір|пике|повтор|знов|опять|ще(?!\p{L})|еще|ещё|нов(?:ий|а|і)(?!\p{L})|цей|ця|інш|перш|перв|друг|трет|один|одна|продовж|з'яв|з’яв|зʼяв|зник|пропа|фікс|фикс|локац|радар|сушк|бляд|кр(?!\p{L})|мкр|рсзв|град(?!\p{L})|артил|герань|гербер|бандер|циркон|іскандер|калібр|в\s+бік|рн(?!\p{L})|р-н|район\p{L}*)|(?<![\d:.])\d{1,2}\s+(?:на|біля|над|в|у|повз|до|з|із|від|от|(?-i:\p{Lu}))(?!\p{Ll})|\d\s*[хx](?!\p{L})|(?<!\p{L})[хx]-?\d\d|🚀|🛵|🏍|✈|🛩|⚠", RegexOptions.IgnoreCase);
    static readonly Regex WeaponSaid = new(@"(?<!\p{L})(?:ціл[ьіея]|цел[иь]|реактив|шах|бпла|дрон|мопед|ракет|каб|балі?ст|баллист|швидкісн|крилат|fpv|фпв|молні|курс|летить|летят|летит|підл[іе]т|пуск)|🚀|🛵|🏍", RegexOptions.IgnoreCase);
    static int WordsIn(string s) => Regex.Matches(s, @"\p{L}{2,}").Count;
    /// Рядок без слова про ціль, зброю чи рух — звичайна новина чи вітання, а не «Ціль» на карті.
    static bool ProseNews(ThreatEvent e, string clean) =>
        e.Kind is ThreatKind.Target or ThreatKind.Unknown && e.Extra is null && !WeaponSaid.IsMatch(e.Raw)
        && (NewsWord.IsMatch(clean) && !WeaponSaid.IsMatch(clean) && WordsIn(clean) >= 3
            || NewsWord.IsMatch(e.Raw)
            || WordsIn(e.Raw) >= 8 && !LiveWord.IsMatch(e.Raw) && !WeaponSaid.IsMatch(clean));

    static TimeSpan CtxTtl(ThreatKind k) => k switch
    {
        ThreatKind.Kab => TimeSpan.FromMinutes(2),       // КАБ летить ~1–2 хв
        ThreatKind.Missile => TimeSpan.FromMinutes(5),   // крилата перетинає область за кілька хвилин
        _ => TimeSpan.FromMinutes(15),
    };

    /// Тип для рядка без типу («Далі Мерефа», «Оболонь»): з контексту каналу.
    (ThreatKind kind, string? extra)? CtxKind(string user, string raw, DateTime at)
    {
        bool cont = Continue.IsMatch(raw);
        // «Ракета на місто‼️», а за хвилину «Далі на Нову Водолагу⚠️» / «Далі на Мерефу⚠️» (16.12 08:29 @monitor1654):
        // ракета, що летіла на обласний центр, «далі» не летить — це реактивний шахед, про який канал писав перед тим.
        if (cont && _ctx.TryGetValue(user, out var cm) && cm.kind == ThreatKind.Missile && at - cm.at < CtxTtl(cm.kind)
            && _lastPlaced.TryGetValue(user, out var lpm) && lpm.kind == ThreatKind.Missile && Capitals.Values.Contains(lpm.place)
            && _ctxDrone.TryGetValue(user, out var dAt) && at - dAt < TimeSpan.FromMinutes(20))
            return (ThreatKind.Drone, null);
        if (_ctx.TryGetValue(user, out var cx) && at - cx.at < CtxTtl(cx.kind) && !(cx.kind == ThreatKind.Kab && cont))
            return (cx.kind, Fresh(cx.extra, cx.at));
        if (_ctxAir.TryGetValue(user, out var ca) && at - ca.at < CtxTtl(ca.kind))
            return (ca.kind, Fresh(ca.extra, ca.at));
        string? Fresh(string? x, DateTime t) => x is not null && HyperName.IsMatch(x) && at - t > TimeSpan.FromMinutes(2) ? null : x;
        return null;
    }

    void RememberKind(string user, ThreatKind kind, string? extra, DateTime at)
    {
        if (kind is not (ThreatKind.Drone or ThreatKind.Missile or ThreatKind.Kab)) return;
        if (kind == ThreatKind.Drone) _ctxDrone[user] = at;
        // РСЗВ — залп, а не ціль, що летить далі: «Дальше курс на Змиев», «Развернулся курсом на Валки»
        // після «РСЗО на Липцы» — це дрон (28.11 01:53–02:16: у харківському каналі вісім «ракет»,
        // що розверталися над областю). Тип РСЗВ наступним постам не передаємо.
        if ((extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase)) { _ctx.Remove(user); return; }
        // «Циркон на Канів», а за 5 хв «Ракета курсом на Новоархангельськ» — це вже не циркон (той долетів за 1–3 хв).
        // Але «Циркон» → «Вишгород», «Буча» того ж каналу за хвилину — той самий Циркон (тип тримаємо 2 хв, див. CtxKind).
        if (ThreatTracker.IsHyper(extra) && !HyperName.IsMatch(extra!)) extra = null;
        _ctx[user] = (kind, extra, at);
        if (kind != ThreatKind.Kab) _ctxAir[user] = (kind, extra, at);
    }

    static readonly Regex AlarmHead = new(
        @"^\W*(?:(?:відбій|отбой)\s+(?:\p{L}+\s+)?(?:тривог|тревог)\p{L}*|(?:повітряна|воздушная)\s+(?:тривога|тревога)|(?:червоний|жовтий|красный|желтый)\s+рівень\s+тривоги|(?:червоний|жовтий)\s+рівень)\W*$",
        RegexOptions.IgnoreCase);
    // Назва — до 4 слів («Великописарівська територіальна громада»): «Реактивний шахед рух на Слатине‼️ 🔴 Харків (Харківська обл.)
    // Червоний рівень…» (13.12 15:13 @kharkov_media) після чистки емодзі — один рядок, і шахед не можна вирізати разом зі списком.
    static readonly Regex AlarmItem = new(@"^\W*(?:[\p{L}'’ʼ\-\.]+\s+){0,3}[\p{L}'’ʼ\-\.]{2,}\s*\((?:[\p{L}'’ʼ\-]+\s+)?(?:обл\.?|област\p{L}*)\)\s*(?<tail>.*)$", RegexOptions.IgnoreCase);
    static readonly Regex AlarmTail = new(@"^\W*(?:(?:відбій|отбой)\s+(?:\p{L}+\s+)?(?:тривог|тревог)|(?:червоний|жовтий)\s+рівень|(?:повітряна|воздушная)\s+(?:тривога|тревога)|будьте\s+обережні)", RegexOptions.IgnoreCase);

    /// Вирізає з поста офіційні списки тривог/відбоїв по районах. (решта, чи був там відбій)
    static (string rest, bool cleared) StripAlarmLists(string clean)
    {
        if (!clean.Contains("обл", StringComparison.OrdinalIgnoreCase)) return (clean, false);
        var lines = clean.Split('\n');
        var drop = new bool[lines.Length];
        bool cleared = false, items = false;
        string Next(int i) => lines.Skip(i + 1).Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i].Trim();
            // «🟢 Відбій тривоги ⏎ • Київ» (14.12 12:26 @UkraineAlarmSignal) — місто без області в дужках, але під заголовком.
            var im = AlarmItem.Match(l);
            if (!im.Success && !Regex.IsMatch(l, @"^[•▪◦]\s*[\p{L}'’ʼ\-\. ]{2,40}$")) continue;
            var tail = im.Success ? im.Groups["tail"].Value.Trim() : "";
            // «• Каховський район (Херсонська обл.)» під заголовком «Відбій тривоги»; «Лозівський район (Харківська обл.)Відбій
            // тривоги»; «Миколаїв (Миколаївська обл.) ⏎ Відбій тривоги. Будьте обережні!». А «Дніпро (Дніпропетровська обл.) ⏎
            // Загроза застосування високошвидкісних цілей» — офіційна ціль, її лишаємо.
            int h = i - 1;
            while (h >= 0 && (lines[h].Trim().Length == 0 || AlarmItem.IsMatch(lines[h].Trim()) && AlarmItem.Match(lines[h].Trim()).Groups["tail"].Value.Trim().Length == 0)) h--;
            bool underHead = tail.Length == 0 && h >= 0 && AlarmHead.IsMatch(lines[h].Trim());
            bool ownTail = AlarmTail.IsMatch(tail), nextTail = tail.Length == 0 && AlarmTail.IsMatch(Next(i));
            if (!underHead && !ownTail && !nextTail || !im.Success && !underHead) continue;
            items = true; drop[i] = true;
            if (underHead) { drop[h] = true; cleared |= Regex.IsMatch(lines[h], "відбій|отбой", RegexOptions.IgnoreCase); }
            if (ownTail) cleared |= Regex.IsMatch(tail, "відбій|отбой", RegexOptions.IgnoreCase);
            if (nextTail)
            {
                int k = i + 1; while (lines[k].Trim().Length == 0) k++;
                drop[k] = true; cleared |= Regex.IsMatch(lines[k], "відбій|отбой", RegexOptions.IgnoreCase);
            }
        }
        if (!items) return (clean, false);
        return (string.Join("\n", lines.Where((_, i) => !drop[i])).Trim(), cleared);
    }

    static bool IsBallisticText(string clean) =>
        (Ballistic.IsMatch(clean) || WeaponCatalog.Match(clean)?.Kind == ThreatKind.Ballistic)
        && !NotBallistic.IsMatch(clean) && clean.Length < 160 && !ThreatTracker.BallisticClear.IsMatch(clean)
        && !BallisticAlert.Forecast.IsMatch(clean) // «До 20 балістичних ракет в Брянську», «ворог підготувався»
        && !Regex.IsMatch(clean, @"відбій|отбой|оцінка|чисто|ніч|ночі|за добу|випустил|застосувал|атакувал|фото|відео|вирв|після|наслідк|влуч|прил[іе]т|удар\w* по", RegexOptions.IgnoreCase);

    // Де і яку ціль канал називав востаннє: до неї стосуються «мінус» і «кружляє» без місця.
    readonly Dictionary<string, (string place, (double lat, double lon) pos, ThreatKind kind, DateTime at)> _lastPlaced = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan StatusTtl = TimeSpan.FromMinutes(12);

    // Що канал щойно писав: той самий «+1 реактивний на Нікополь» ще раз за пів хвилини (28.11: @Karkivw через 8 с,
    // @ShahedChernihiv через 6 с, @Radar_Dnipra через 25 с) — подвійний пост, а не ще один борт. Пізніший повтор
    // (2–6 хв) у потоці з Брянщини — часто справді новий, його не чіпаємо.
    readonly Dictionary<string, DateTime> _recentText = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan RepeatTtl = TimeSpan.FromSeconds(90);

    bool Repeat(SourceInfo src, string text, DateTime at)
    {
        // Лише пости «+2 на X», «ще 2 на X», «нові реактивні…»: звичайний повтор («Далі Лозова») — це оновлення
        // тієї ж цілі (і тримає її живою), а повтор із «+» ставив ще одну.
        if (!Slang.NewTarget(Clean(text))) return false;
        var norm = Regex.Replace(Clean(text).ToLowerInvariant(), @"[^\p{L}\d+]+", " ").Trim();
        if (norm.Length < 4) return false;
        var key = src.User + "|" + norm;
        bool rep = _recentText.TryGetValue(key, out var was) && at - was >= TimeSpan.Zero && at - was <= RepeatTtl;
        _recentText[key] = at;
        if (_recentText.Count > 4000)
            foreach (var k in _recentText.Where(p => at - p.Value > RepeatTtl).Select(p => p.Key).ToList()) _recentText.Remove(k);
        return rep;
    }

    // «припинила існування. ⏎ попередньо був циркон з Курської», «Ракета зникла в межах Ічні» — мінус ракеті, хоч
    // останньою канал писав про реактивний шахед (6.12 14:56 @PhantomChe: мінус пішов шахеду біля Десни).
    static bool RocketPost(string text) =>
        Regex.IsMatch(text, @"ракет|циркон|кинджал|кинжал|балісти|баллист|іскандер|искандер|швидкісн|скоростн", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(text, @"шахед|шахід|бпла|дрон|реактивн|мопед|каб(?!\p{L})", RegexOptions.IgnoreCase);

    /// Основний вхід: повідомлення з каналу каталогу. Спершу — рядки-статуси («мінус», «-1»,
    /// «кружляє»), решта поста («Цей мінус. ⏎ Реактив на Дніпро») йде у звичайний розбір.
    public HubResult Process(SourceInfo src, string text, DateTime at)
    {
        lock (_gate)
        {
            _postAt = at;
            if (Repeat(src, text, at)) return new HubResult(HubVerdict.Noise, [], "повтор поста каналу");
            // Попередження «загроза ракет Х-59 по …», «ракетна небезпека» без жодної ракети в польоті — до розбору по рядках
            // (інакше рядок «пуск ракет по Харьковской области» сам ставав ракетою на Харківщині).
            // «Крилаті ракети повз Воронезьку область. Очікуємо входження в наш повітряний простір через Харківську/Сумську
            // область протягом 30 хвилин» (11.12 09:34 @kharkov_media) — ракети ще над рф: не село Сумське на Харківщині.
            if (text.Length < 300 && EntryForecast.IsMatch(text) && !ClearWord.IsMatch(text)
                && !Regex.IsMatch(EntryForecast.Replace(text, " "), @"(?<!\p{L})(?:на|над|біля|повз|курсом на)\s+(?-i:\p{Lu})(?!\p{L}*(?:ськ|цьк|зьк)\p{L}*\s+обл)", RegexOptions.IgnoreCase))
                return new HubResult(HubVerdict.Noise, [], "прогноз входження ракет (ще над рф)");
            if (text.Length < 250 && MissileThreatOnly.IsMatch(text) && !MissileFlight.IsMatch(text) && !Ballistic.IsMatch(text)
                && !ClearWord.IsMatch(text))
            {
                // «Загроза пусків Х-59❗️» — район каналу пам'ятаємо: наступна «ракета на місто» — це Х-59, а не балістика.
                if (TacticalMissile.IsMatch(text))
                    foreach (var o in src.Oblasts)
                        if (Capitals.TryGetValue(o, out var xc0) && ThreatGeo.Resolve(xc0) is { } xg0) _x59.Add(((xg0.lat, xg0.lon), at));
                return new HubResult(HubVerdict.Noise, [], "загроза пусків ракет (ще не летять)");
            }
            var statuses = new List<HubStatus>();
            bool missiles = false;
            var rest = new List<string>();
            // Clean викидає рядки з самих розділових знаків, а «-» — це мінус (@Karkivw).
            var cleaned = Clean(text);
            var lines = (cleaned.Length == 0 && Slang.ShotCount(text) is not null ? text.Trim() : cleaned).Split('\n');
            bool calm = false;        // у пості є «чисто / загроз немає / не фіксується»
            bool lostTail = false;    // і це «не фіксується» в КІНЦІ поста — про ціль вище
            int restBeforeLost = 0;
            foreach (var raw in lines)
            {
                // «Біля Києва наразі все чисто», «Загрози для області немає», «В області чисто на зараз»,
                // «БпЛА на Дергачи не фиксируется» — не ціль (28.11 12:01: «чисто біля Києва» стало «Ціль Київ»
                // → бот: тривога на Деміївці; «на зараз» → шахед на Заріг). Такі речення вирізаємо, решту
                // рядка («В області чисто ⏎ Один підходить до Теплика») розбираємо як зазвичай.
                // «По ударным на Валки и Максимовку - чисто» — увесь рядок про «чисто», тож ріжемо лише по реченнях.
                var segs = Regex.Split(raw, @"(?<=[.!?;])\s+");
                var keep = segs.Where(g => !CalmSeg.IsMatch(g)).ToList();
                if (keep.Count < segs.Length)
                {
                    calm = true;
                    if (segs.Any(g => CalmSeg.IsMatch(g) && NotFixed.IsMatch(g))) { lostTail = true; restBeforeLost = rest.Count; }
                }
                // Після «не фіксується» ще одна ціль («…Другий на Долинське») — це вже інша, а не загублена.
                else if (lostTail && ThreatParser.Parse(raw, null).Any(e => e.City is not null)) lostTail = false;
                var line = string.Join(" ", keep).Trim();
                if (line.Length == 0) continue;
                if (Slang.MissilesDone(line)) { missiles = true; continue; }
                // Спершу місце: «Ізюм мінус 2» — про Ізюм, а не про останню ціль каналу.
                string? named = Slang.ShotPlace(line);
                int? shot = named is null && !Slang.Sad(text) ? Slang.ShotCount(line) : null;
                int? lost = named is null && shot is null ? Slang.LostCount(line) : null;
                if (lost is { } gone)
                {
                    if (_lastPlaced.TryGetValue(src.User, out var lg) && at - lg.at <= StatusTtl)
                        statuses.Add(new(lg.pos, lg.place, RocketPost(text) ? ThreatKind.Missile : lg.kind, gone, false, Lost: true));
                    continue;
                }
                bool circling = shot is null && named is null && Slang.CirclingStatus(line);
                if (shot is null && named is null && !circling) { rest.Add(line); continue; }
                if (named is not null && Locate(named, null, src, false, out _) is { } ng)
                    statuses.Add(new((ng.lat, ng.lon), ng.name, ThreatKind.Target, Slang.ShotPlaceCount(line), false));
                else if (_lastPlaced.TryGetValue(src.User, out var lp) && at - lp.at <= StatusTtl)
                    statuses.Add(new(lp.pos, lp.place, !circling && RocketPost(text) ? ThreatKind.Missile : lp.kind, shot ?? (circling ? 0 : 1), circling));
            }
            // «Ударный курсом на Старый Салтов ⏎ 🟡не фиксируется», «Далее Ч. Лозовая ⏎ Upd, Не фиксируется» — ціль
            // з цього поста вже загубили: не ставимо її (і гасимо, якщо канал назвав її раніше).
            if (lostTail && restBeforeLost > 0)
            {
                rest.RemoveRange(0, Math.Min(restBeforeLost, rest.Count));
                if (_lastPlaced.TryGetValue(src.User, out var lg2) && at - lg2.at <= StatusTtl)
                    statuses.Add(new(lg2.pos, lg2.place, lg2.kind, 1, false, Lost: true));
            }
            // «По балістиці чисто. ⏎ Дніпрята, стан справ?» (15.12 20:29 @veselyy_pivden) — після «чисто по балістиці/ракетах»
            // рядок без назви засобу — не ціль (ставав балістикою на село Дніпряни на Херсонщині).
            if (calm && (ThreatTracker.BallisticClear.IsMatch(text) || ThreatTracker.MissileClear.IsMatch(text)))
                rest.RemoveAll(l => !DroneWord.IsMatch(l) && !RocketWord.IsMatch(l) && !Ballistic.IsMatch(l));
            // Весь пост — «чисто»: відбій (якщо так і сказано) або шум, але не ціль.
            if (calm && rest.Count == 0 && statuses.Count == 0 && !missiles)
            {
                var whole = ProcessPost(src, text, at);
                // «По ударным на Валки и Максимовку - чисто» — чисто лише там, а не відбій по всій області каналу.
                if (whole.Verdict == HubVerdict.AllClear && !Regex.IsMatch(text, @"област|обл\.|регіон|по області|в області", RegexOptions.IgnoreCase)
                    && ThreatParser.Parse(Slang.Normalize(Clean(text)), null).Any(e => e.City is not null))
                    return new HubResult(HubVerdict.Noise, [], "чисто в названих місцях");
                return whole.Verdict is HubVerdict.AllClear or HubVerdict.Noise or HubVerdict.News
                    ? whole : new HubResult(HubVerdict.Noise, [], "чисто / не фіксується");
            }
            // Збита ціль не чекає другого джерела, щоб знову з'явитись.
            foreach (var s in statuses.Where(s => s.Shot > 0))
                foreach (var k in _clusters.Where(c => c.Value.Place == s.Place && !c.Value.Confirmed).Select(c => c.Key).ToList())
                    _clusters.Remove(k);
            var body = statuses.Count == 0 && !missiles && rest.Count == lines.Length ? text : string.Join("\n", rest);
            var r = rest.Count > 0 ? ProcessPost(src, body, at)
                  : new HubResult(statuses.Count > 0 || missiles ? HubVerdict.Status : HubVerdict.Noise, [], "статус без місця");
            // Канал написав про місце, якого ми не знайшли: наступний «мінус» — про ту ціль, а не про
            // попередню, тож чужу живу ціль з карти не знімаємо.
            if (r.Verdict == HubVerdict.Unplaced) _lastPlaced.Remove(src.User);
            bool full = NoteFullList(src.User, text, at);
            return r with { Statuses = statuses, MissilesDone = missiles, FullList = full };
        }
    }

    // ── Зведення-списки «✈️Житомирщина: ⏎ →Коростишів (2х). ⏎ ✈️Дніпропетровщина: ⏎ →Шахтарське/Петропавлівка …»
    // (@radar_top_ua, @povitryanatrivogaaa кожні 10–15 хв). Нове повне зведення каналу — це вся його картина зараз:
    // шахед «Славгород ×2» з зведення 08:43, якого в зведенні 08:55 по Дніпропетровщині вже нема, — не висить ще 27 хв
    // (18.12 09:10). Лише для міток, які бачили тільки такі канали, і лише в областях, які нове зведення називає.
    readonly Dictionary<string, (DateTime at, HashSet<string> oblasts)> _fullLists = new(StringComparer.OrdinalIgnoreCase);
    static readonly Regex ListHeader = new(@"^[^\p{L}\n]*(\p{L}[\p{L}'’ʼ\- .]{2,28}?)\s*:\s*$", RegexOptions.Multiline);

    bool NoteFullList(string user, string text, DateTime at)
    {
        var obl = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ListHeader.Matches(text))
            if (OblastHint(m.Groups[1].Value) is { } o) obl.Add(o);
        if (obl.Count < 3 || !Regex.IsMatch(text, @"^\W*→", RegexOptions.Multiline)) return false;
        _fullLists[user] = (at, obl);
        return true;
    }

    /// Мітку бачили лише канали-зведення, і кожен з них пізніше дав повне зведення з її областю, де її вже нема.
    public bool ListOutdated(IReadOnlyCollection<string> srcs, DateTime lastUpdate, (double lat, double lon) pos, DateTime now)
    {
        lock (_gate)
        {
            if (srcs.Count == 0) return false;
            var obl = Geo.Canonical(OblastGeo.Region(pos.lat, pos.lon));
            if (obl is null) return false;
            foreach (var s in srcs)
                if (!_fullLists.TryGetValue(s, out var fl) || fl.at <= lastUpdate.AddSeconds(20) || now - fl.at > TimeSpan.FromMinutes(20)
                    || !fl.oblasts.Contains(obl))
                    return false;
            return true;
        }
    }

    HubResult ProcessPost(SourceInfo src, string text, DateTime at)
    {
        lock (_gate)
        {
            var st = _stats.TryGetValue(src.User, out var s0) ? s0 : (_stats[src.User] = new Stat());
            st.Msgs++; st.Last = at;
            Expire(at);

            var clean = Slang.Normalize(Clean(text));
            // «15 і 16-та ракети на Київ!», «22, 23 і 24-та ракети» (22.12 23:28 @totallzrada) — порядкові номери: це 2 і 3 ракети, а не
            // «Балістика ×15 / ×22» над Києвом.
            clean = OrdinalRockets.Replace(clean, m => { int n = Regex.Matches(m.Value, @"\d+").Count; return (n > 1 ? $"ще {n} " : "ще 1 ") + m.Groups["w"].Value; });
            // «1 БР на Корюківку ⏎ 2 БР на Березань» (22.12 23:29) — балістична ракета, а не крилата.
            clean = Regex.Replace(clean, @"(?m)^(\W*\d{1,2}\s*[хxХX]?\s*)БР(?=\s+(?:на|в|у|курс|повз|через)\s)", "$1балістики");
            // Списки тривог/відбоїв по районах («🟢 Відбій тривоги ⏎ • Бериславський район (Херсонська обл.) ⏎ • Генічеський
            // район…», «🟢 Миколаїв (Миколаївська обл.) ⏎ Відбій тривоги. Будьте обережні!») — не цілі в центрах районів
            // (13–15.12 @pivden_varta / @kharkov_media: по 5 «Цілей» на Херсонщині й Миколаївщині по 10+ хв після відбою).
            if (StripAlarmLists(clean) is var (rest0, cleared) && rest0 != clean)
            {
                if (!rest0.Any(char.IsLetter)) // лишився хіба час «00:27»
                { st.Noise++; return cleared ? new(HubVerdict.AllClear, [], "відбій по районах") : new(HubVerdict.Noise, [], "тривога по районах (є з офіційного API)"); }
                clean = rest0;
            }
            if (clean.Length == 0 || Fundraise.IsMatch(clean) && clean.Length > 60)
            { st.Noise++; return new(HubVerdict.Noise, [], "шум"); }
            if (LevelOnly(text))
            { st.Noise++; return new(HubVerdict.Noise, [], "колір рівня тривоги"); }
            // «🚨Одеський район» (23.12 10:59 @temporis_odesa), «Тревога, Болградский район (там без целей)» (10:41 @ReniHub) — тривога
            // в районі, а не ціль у його центрі (на карті повзли «ракети» по Одещині).
            if (Regex.IsMatch(text, @"^\W*🚨\W*[\p{L}'’ʼ\-]+\s+(?:район|р-н)\W*$", RegexOptions.IgnoreCase)
                || Regex.IsMatch(clean, @"^\W*(?:тривога|тревога)\W+[\p{L}'’ʼ\-]+\s+(?:район|р-н)(?!\p{L})", RegexOptions.IgnoreCase) && !DroneWord.IsMatch(clean) && !RocketWord.IsMatch(Regex.Replace(clean, @"без\s+цел\p{L}*|без\s+ціл\p{L}*", "", RegexOptions.IgnoreCase)))
            { st.Noise++; return new(HubVerdict.Noise, [], "тривога в районі (є з офіційного API)"); }
            // «‼️Ракета Х-69 на ТЕЦ-6, Київ.» — той самий пост того ж каналу через 9 хв, коли вже чисто (23.12 13:32 і 13:40): крилата за цей
            // час пролітає 100+ км, тож це дубль, а не нова. Балістику так не чіпаємо: «Балістика на Київ» щоразу інша.
            if (clean.Length < 200 && Cruise.IsMatch(HyperName.Replace(clean, " ")) && !Ballistic.IsMatch(clean))
            {
                foreach (var k in _cruiseSaid.Where(x => at - x.Value.first > TimeSpan.FromMinutes(40)).Select(x => x.Key).ToList()) _cruiseSaid.Remove(k);
                var ck = src.User + "|" + Regex.Replace(clean.ToLowerInvariant(), @"[^\p{L}\d]+", " ").Trim();
                if (!_cruiseSaid.TryGetValue(ck, out var cs)) _cruiseSaid[ck] = (at, at);
                else if (at - cs.first >= TimeSpan.FromMinutes(5) && at - cs.last >= TimeSpan.FromMinutes(3))
                { _cruiseSaid[ck] = (cs.first, at); st.Noise++; return new(HubVerdict.Noise, [], "дубль старого поста про крилату"); }
                else _cruiseSaid[ck] = (cs.first, at);
            }
            // «🔴 Шосткинський р-н ⏎ Рівень підвищено до червоного» — зміна рівня тривоги району, а не ціль у ньому.
            if (Regex.IsMatch(text, @"(?:рівень|уровень)\s+(?:тривоги\s+|тревоги\s+)?(?:підвищено|знижено|повышен|понижен|змінено)\p{L}*\s+до\s", RegexOptions.IgnoreCase)
                && !DroneWord.IsMatch(clean) && !RocketWord.IsMatch(clean) && clean.Length < 200)
            { st.Noise++; return new(HubVerdict.Noise, [], "рівень тривоги (є з офіційного API)"); }
            // «🗞 …» — рубрика новин (@nikalert); «удар по Новобаварському району — Терехов» — постфактум.
            // «⚡️Прилет Новобаварском районе», «є загиблі. — Терехов» — постфактум навіть коротко: ціль
            // уже не летить, а «Терехов» ставав селом Терни.
            // «Наслідки вчорашньої атаки по підприємству на Хмельниччині, – ДСНС» (27.11, @khmlv) — коротка, але постфактум.
            // «🌾 Пожежа сталася у зерносушці на Житомирщині, – ДСНС. ⏎ У селі…» (29.11) — підпис у кінці будь-якого рядка.
            if (Regex.IsMatch(clean, @"наслідк\w*\s+(?:\p{L}+\s+){0,2}(?:атак|удар|обстріл)|вчорашн\w*\s+(?:\p{L}+\s+)?(?:атак|удар|обстріл)|[–—-]\s*(?:дснс|ова|ова\.|поліці\w*|нацполіці\w*)\s*\.?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline))
            { st.News++; return new(HubVerdict.News, [], "новина постфактум"); }
            if (text.TrimStart().StartsWith("🗞") || Impact.IsMatch(clean) && clean.Length < 200
                || AfterNews.IsMatch(clean) && clean.Length > 70 || Summary.IsMatch(clean) || Quote.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "новина (не жива загроза)"); }
            if (TargetList.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "перелік можливих цілей (прогноз)"); }

            // Літак, а не ціль: «Ця СУ-34 пролітає ТОТ Маріуполь, курс в напрямку ТОТ Бердянськ» (29.11, @eyes_everywhere_ua —
            // «Ціль» над Бердянськом щохвилини). Пуски КАБ/ракет з нього — окремі пости зі словом «КАБ»/«ракета».
            if (Regex.IsMatch(clean, @"(?<!\p{L})(?:су|ту|міг|миг|mig|su|tu)[-\s]?\d{2}|(?<!\p{L})(?:борт|літак|самолет|петух)\p{L}*", RegexOptions.IgnoreCase)
                && !DroneWord.IsMatch(clean) && !RocketWord.IsMatch(clean) && !Regex.IsMatch(clean, @"бомб|умпк|фаб", RegexOptions.IgnoreCase))
            { st.Noise++; return new(HubVerdict.Noise, [], "авіація (не ціль у повітрі)"); }

            // Стратегічна авіація далеко: «5 бортів Ту-160 з далекого сходу в повітрі, під ранок можуть бути крилаті ракети
            // х-101» (5.12, ставало «Ракета ×5»), «Пуски Х-101 з бортів Ту-160» — ракети ще не над Україною.
            if (Slang.FarStrategic(clean))
            { st.Noise++; return new(HubVerdict.Noise, [], "стратегічна авіація (ракети ще не над Україною)"); }

            // Вихід авіації на рубежі пуску — попередження, а не ракета в повітрі: «✈️ Вихід бортів Тактичної авіації на пускові
            // рубежі над Кримом для ймовірних запусків керованих авіаційних ракет» (2.12 02:03, @war_monitor) ставило
            // «ракету» над Кримом за 570 км від Закарпаття. Самі пуски — окремі пости («пуск», «курс»).
            if (Regex.IsMatch(clean, @"(?:вихід|виліт|зліт|злет)\p{L}*\s+(?:\p{L}+\s+){0,2}?(?:борт|літак|авіаці|су-|ту-)|пусков\p{L}*\s+рубеж|рубеж\p{L}*\s+пуск", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(clean, @"(?<!\p{L})(?:курс|напрям|летить|пуск(?!ов)|пуски|→)", RegexOptions.IgnoreCase))
            { st.Noise++; return new(HubVerdict.Noise, [], "вихід авіації на рубежі (попередження)"); }

            // Прогноз ракетного удару без цілі в повітрі: «Є інформація про можливий російський ракетний удар вранці по Києву —
            // Зеленський» (1.12 08:40, @radar_top_ua) ставило ракету на Київ. «Карта по ракетах станом на зараз:» (1.12 10:01,
            // @deraketaua) — підпис до картинки, а не ціль.
            if (RocketWord.IsMatch(clean) && !DroneWord.IsMatch(clean) && clean.Length < 420
                && (BallisticAlert.Forecast.IsMatch(clean) || Regex.IsMatch(clean, @"^\W*(?:карта|мапа)\s+(?:по\s+|руху\s+|ракет)", RegexOptions.IgnoreCase))
                // «Напрям» — лише як курс («у напрямку Києва»): «попередження для південного напрямку» (1.12 21:52,
                // @eRadarrua: «Окрім загрози завдання ракетних ударів по Києву… протягом ночі») — прогноз, а ставало
                // ракетою на Київ від межі Чернігівщини, що летіла через зону відбою.
                && !Regex.IsMatch(clean, @"(?<!\p{L})(?:курс|(?:у|в)\s+напрям|летить|пуск(?!ов)|пуски|→|\+\s*\d)", RegexOptions.IgnoreCase))
            { st.Noise++; return new(HubVerdict.Noise, [], "прогноз/карта ракет (не ціль)"); }

            // Погода й загальні новини без жодного слова про засоби («27 листопада на Харківщині температура…
            // від 4° морозу» від @zlatopil24_7 ставало «ціль ×27 на Харківщині», 27.11).
            if (Regex.IsMatch(clean, @"температур|опад|мороз|°|погод|синоптик|ожеледиц|снігопад|хуртовин", RegexOptions.IgnoreCase)
                && !DroneWord.IsMatch(clean) && !RocketWord.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "погода/новина"); }

            // Комуналка: вода, світло, тепло («⚡️Зупинилася насосна станція та призупинили воду у Синельниковому…
            // через аварійне відключення світла» від @cxidua ставало «Ціль на Харків», 28.11 00:06).
            if (Regex.IsMatch(clean, @"насосн|подач\w*\s+води|водопостач|водоканал|без\s+води|аварійн\w*\s+відключ|відключ\w*\s+(?:світла|електро)|знеструм|теплопостач|опаленн|графік\w*\s+відключ|черг\w*\s+відключ", RegexOptions.IgnoreCase)
                && !DroneWord.IsMatch(clean) && !RocketWord.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "комуналка/новина"); }

            // «Запоріжжя/район – без локаційних загроз» — повідомлення, що цілі нема.
            if (Regex.IsMatch(clean, @"(?<!\p{L})без\s+(?:\p{L}+\s+)?загроз", RegexOptions.IgnoreCase) && clean.Length < 120)
            { st.Noise++; return new(HubVerdict.Noise, [], "без загроз"); }

            // Артилерія — не повітряна ціль («Нікополь та громада ⏎ Загроза артобстрілу»).
            if (Regex.IsMatch(clean, @"обстріл", RegexOptions.IgnoreCase) && !DroneWord.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "обстріл (не ціль у повітрі)"); }

            // Відбій від місцевого спостерігача свого регіону / офіційного.
            // «Кр.Ріг : + Тривога по Бандероль ⏎ Наразі локаційно чисто, тривога дана превентивно» — це
            // тривога, а не відбій (24.11: знімало 9 цілей по всій Дніпропетровщині).
            if (Clear.IsMatch(clean) && clean.Length < 90 && Regex.IsMatch(clean, @"превентивн|тривог\w*\s+(?:дана|оголошен)", RegexOptions.IgnoreCase))
            { st.Noise++; return new(HubVerdict.Noise, [], "превентивна тривога (не відбій)"); }
            if (Clear.IsMatch(clean) && clean.Length < 90)
            {
                string? obl = src.Oblasts.Length == 1 ? src.Oblasts[0] : null;
                if (src.Tier == SourceTier.Official || RaionWord.IsMatch(clean)) obl = null;
                // «Зпр: чисто» від нікопольського каналу — про Запорізьку, а «Кр.Ріг : чисто» — лише про місто:
                // область каналу цілком не знімаємо.
                if (Regex.Match(clean, @"^\W*([\p{L}][\p{L}.'’ʼ\-]{1,20})\s*:") is { Success: true } ch0)
                    obl = OblastHint(ch0.Groups[1].Value.TrimEnd('.')) is { } ho0 ? (src.Tier == SourceTier.Official ? null : ho0) : null;
                return new(HubVerdict.AllClear, [], "відбій", obl ?? (src.Tier == SourceTier.Official ? "*" : null));
            }
            // «Сильний вітер прогнозують сьогодні на Прикарпатті, – ГМЦ» (16.12 08:39) — погода, а не ціль у центрі області.
            if (Weather.IsMatch(clean) && !Regex.IsMatch(clean, ThreatParser.DroneRe + @"|ракет|балісти|баллист|крилат|\bкаб|шахед", RegexOptions.IgnoreCase))
            { st.News++; return new(HubVerdict.News, [], "погода"); }
            if (Memorial.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "памʼять/новина"); }
            if (Chatter.IsMatch(clean))
            { st.Noise++; return new(HubVerdict.Noise, [], "подяка/порада/зведення"); }
            // «Загалом через Сумщину, Полтавщину щонайменше 30 БПЛА» — підсумок, а не 30 дронів в одній точці.
            if (Rollup.IsMatch(clean) && clean.Length < 250)
            { st.Noise++; return new(HubVerdict.Noise, [], "підсумок по областях"); }
            // Підсумок ракетної атаки (1.12 11:41–11:44, уже після останньої ракети): «Загалом було випущено близько 30
            // крилатих ракет по Черкаській дамбі», «До 30 крилатих ракет росіяни скерували по Черкащині», «Було застосовано
            // 32 крилаті ракети» — ставало «Ракета ×30» на карті, і радар показував 60 ракет, коли вже було чисто.
            if (RocketTally.IsMatch(clean))
            { st.News++; return new(HubVerdict.News, [], "підсумок атаки"); }
            // Зведення по кількох областях: «До 20 крилатих ракет … над Київською, Черкаською, Кіровоградською та Полтавською
            // областями» — не 20 ракет в одній точці.
            if (Regex.IsMatch(clean, @"(?<!\d)(?:[5-9]|\d{2})\s*(?:х\s*)?(?:крилат|ракет|кр(?!\p{L}))", RegexOptions.IgnoreCase)
                && Regex.Matches(clean, @"(?<!\p{L})\p{Lu}\p{L}+(?:ською|цькою|зькою|ській|цькій|щині|ччині)(?!\p{L})").Count >= 2
                && Regex.IsMatch(clean, @"област|щин|ччин", RegexOptions.IgnoreCase) && clean.Length < 300)
            { st.Noise++; return new(HubVerdict.Noise, [], "ракети по кількох областях (зведення)"); }
            // Балістика — лише коротке живе попередження (довга «оцінка загроз на ніч» — ні).
            // Запам'ятовуємо час і район пуску: наступна «ракета на Харків» — це вона.
            // «Загроза пусків Х-59❗️», «Возможны повторные пуски Х-59 около 8:55-9:10» (16.12 Харків) — запам'ятовуємо район каналу.
            if (TacticalMissile.IsMatch(clean))
                foreach (var o in src.Oblasts)
                    if (Capitals.TryGetValue(o, out var xc) && ThreatGeo.Resolve(xc) is { } xg) _x59.Add(((xg.lat, xg.lon), at));
            bool ballisticText = IsBallisticText(clean);
            // «🚀Швидкісна ціль на Харків» (16.12 08:29 @kpszsu) за 9 хв після «Загроза пусків Х-59» харківських моніторів — та сама
            // Х-59, а не балістика (на карті було дві мітки на одну ракету, і «Ракета на місто» після неї ставала балістикою).
            bool fastX59 = ballisticText && !BallExplicit.IsMatch(clean) && !OfficialFast.IsMatch(clean)
                           && ThreatParser.Parse(clean, src.Oblasts.Length == 1 ? src.Oblasts[0] : null).Any(e => X59Near(e.City, at));
            // «2 швидкісні на Богодухів» (20.11 06:43 @monitor1654), а ПС і монітори поруч пишуть «крилаті ракети в р-ні Богодухова» —
            // ті самі крилаті, а не балістика ×8.
            bool fastCruise = ballisticText && !fastX59 && !BallExplicit.IsMatch(clean) && !HyperName.IsMatch(clean) && !OfficialFast.IsMatch(clean) && _cruisePts.Count > 0
                              && ThreatParser.Parse(clean, src.Oblasts.Length == 1 ? src.Oblasts[0] : null)
                                             .Any(e => e.City is { } fc && (BigCity(fc) ?? PlaceFinder.Unique(fc)) is { } fg0
                                                       && _cruisePts.Any(c => at - c.at < TimeSpan.FromMinutes(10) && ThreatGeo.Km(c.pos, (fg0.lat, fg0.lon)) <= 60));
            if (fastX59 || fastCruise) ballisticText = false;
            if (at - _ballAt > TimeSpan.FromMinutes(10)) _ballFrom = null;
            if (ballisticText)
            {
                // Офіційне «Загроза застосування високошвидкісних цілей» буває й під Х-59/Х-31 із Су-34 (14.12 22:52 Запоріжжя:
                // «Ракета на Запоріжжя» після нього ставала балістикою) — це ще не «щойно була балістика».
                if (!(OfficialFast.IsMatch(clean) && clean.Contains("високошвидкісн", StringComparison.OrdinalIgnoreCase))) _ballAt = at;
                if (Slang.BallisticThreat(clean)) _ballThreatCh[src.User] = at;
                if (ThreatParser.FromOf(clean) is { } bf && LaunchSites.Resolve(bf) is not null) _ballFrom = bf;
            }
            // «Ракета Х-101 покинула територію України та полетіла на Польське місто Жешув» (20.11 07:31) — ставало «Поліське».
            if (Regex.IsMatch(clean, @"(?:покинул|вилетіл|залетіл|полетіл)\p{L}*[^.!?\n]{0,60}(?:польськ|польщ|румун|молдов|словач|угорщ)|покинул\p{L}*\s+(?:територ|повітрян)\p{L}*[^.!?\n]{0,12}\s+україн", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(clean, @"\n\s*\S.*(?:курс|на\s+\p{Lu})", RegexOptions.None))
            { st.News++; return new(HubVerdict.News, [], "вилетіла за межі України"); }
            // «близько 10 ракет застосовувано в напрямку Київщини за останні 30 хв» (14.10 05:40) — підсумок, а не ×10 на карті 14 хв.
            if (Regex.IsMatch(clean, @"(?:застосов|випу[сщ]|запу[сщ]|(?<!\p{L})пу[сщ])\p{L}*\s[^\n]*за\s+(?:останн|последн)", RegexOptions.IgnoreCase))
            { st.News++; return new(HubVerdict.News, [], "підсумок залпу"); }
            if (!ballisticText && Regex.IsMatch(clean, @"^очікуємо|^чекаємо|^буде\s", RegexOptions.IgnoreCase))
            { st.Noise++; return new(HubVerdict.Noise, [], "очікування"); }

            // «Загроза балістики з Брянська» — попередження, а не ракета в повітрі: на карту не йде.
            if (ballisticText && Slang.BallisticThreat(clean))
                return new(HubVerdict.Ballistic, [], clean.Replace("\n", " ")) { ThreatOnly = true };

            // ── розбір ──
            string? dflt = src.Oblasts.Length == 1 ? src.Oblasts[0] : null;
            // Але йде атака крилатими (бандеролі/Х-59) — «6 ракет на Чорноморськ» це вони, а не
            // балістика через одну «швидкісну ціль на Затоку» (2.11: «Балістика ×10»).
            // «Пуски Калібрів з моря» (7.10 03:18) — у небі України за годину: крилатими вважаємо лише там, де їх уже бачать
            // (_cruisePts), інакше балістика на Київ 10 хв ставала «Ракета (Калібр) ×10 Троєщина».
            // «Циркон» / «Онікс» летять як балістика (3–9 тис. км/г), а не як крилаті: 14.10 (39 балістичних, з них 25 Цирконів, жодної
            // крилатої) кожен пост про Циркон на 10 хв вимикав «ракета одразу після балістики — балістика», і «РАКЕТА курсом на
            // Киев», «Вишгород», «Буча» ставали крилатими на 800 км/г, що повзли картою ще 5 хв.
            _postCruise = Regex.IsMatch(clean, @"(?<!\p{L})(?:КР|кр)(?!\p{L}|\.)|(?<!\p{L})[хХxX]-?(?:101|555|59|69)(?!\d)|калі?[иі]?бр|крилат|крылат|іскандер-?\s*к(?!\p{L})");
            if (HyperName.IsMatch(clean) && !MissileThreatOnly.IsMatch(clean) && !ClearWord.IsMatch(clean)
                     && !Regex.IsMatch(clean, @"можлив|ймовірн\p{L}*\s+застосув|підготов|ночі|запас", RegexOptions.IgnoreCase)) _ballAt = at;
            bool recentBall = at - _ballAt < TimeSpan.FromMinutes(4);
            // «По КР ⏎ 3 на Баштанку ⏎ 3 на Новий Буг» (11.12 10:47) — заголовок називає тип для всіх рядків без свого:
            // інакше 17 крилатих стояли на карті як «Ціль» 250 км/г.
            bool cruiseHead = CruiseHead.IsMatch(clean);
            var events = ThreatParser.Parse(clean, dflt)
                .Where(e => e.Kind is not (ThreatKind.AllClear or ThreatKind.Aviation) && !NotLiveAbout(e.Raw, e.City))
                .Select(e =>
                {
                    if (cruiseHead && e.Kind is (ThreatKind.Target or ThreatKind.Unknown) && !DroneWord.IsMatch(e.Raw))
                        return e with { Kind = ThreatKind.Missile, Extra = "крилата" };
                    // «Балістика на Харків», «Швидкісна на Харків!» — ціль-балістика (не крилата/«ціль»).
                    // Але не бандероль/крилата чи РСЗВ, названі в самому рядку.
                    if (fastX59 && e.Kind is ThreatKind.Missile or ThreatKind.Target or ThreatKind.Unknown or ThreatKind.Ballistic)
                        return e with { Kind = ThreatKind.Missile, Extra = e.Extra ?? "Х-59" };
                    if (fastCruise && e.Kind is (ThreatKind.Missile or ThreatKind.Target or ThreatKind.Unknown or ThreatKind.Ballistic))
                        return e with { Kind = ThreatKind.Missile, Extra = "крилата" };
                    bool notBall = Cruise.IsMatch(e.Raw) || (e.Extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase);
                    if (ballisticText && !notBall && e.Kind is ThreatKind.Missile or ThreatKind.Target or ThreatKind.Unknown)
                        e = e with { Kind = ThreatKind.Ballistic };
                    // «Ракета курсом на Харків» за хвилину після «загрози балістики з Бєлгорода» — балістика.
                    if (recentBall && e.Kind == ThreatKind.Missile && !notBall
                        && !CruiseNear(e.City is { } cc && (BigCity(cc) ?? PlaceFinder.Unique(cc)) is { } cg0 ? (cg0.lat, cg0.lon) : null, at))
                        e = e with { Kind = ThreatKind.Ballistic };
                    if (e.Kind != ThreatKind.Ballistic) return e;
                    // «Балістика повз Чернігів на Київ» — летить 1–3 хв: важить ціль (Київ), а не те, повз що.
                    if (e.Fallback is { } bt && e.Toward is not null) e = e with { City = bt, Fallback = null };
                    // «Загроза балістики з Бєлгорода» — Бєлгород не ціль, а район пуску.
                    if (e.City is { } bc && LaunchSites.FromText(bc) is not null) e = e with { City = null, From = e.From ?? bc };
                    return e.From is null && _ballFrom is { } bfr ? e with { From = bfr } : e;
                })
                // Балістика з названим містом («Іскандер-М на Харків») — на карту; без міста або
                // лише загроза («Підвищена загроза балістики на Київ») — попередження.
                .Where(e => !(e.Kind == ThreatKind.Ballistic && (e.City == null || Slang.BallisticThreat(e.Raw))))
                .ToList();
            if (events.Count > 0 && events.RemoveAll(e => ProseNews(e, clean)) > 0 && events.Count == 0)
            { st.News++; return new(HubVerdict.News, [], "новина без цілі"); }
            // «По балістиці чисто. ⏎ Дніпрята, стан справ?» (15.12 20:29 @veselyy_pivden) — відбій, а не балістика на село Дніпряни.
            if (ThreatTracker.BallisticClear.IsMatch(clean) || ThreatTracker.MissileClear.IsMatch(clean))
            {
                events = events.Where(e => e.Kind is ThreatKind.Drone or ThreatKind.Kab or ThreatKind.Fpv || DroneWord.IsMatch(e.Raw)).ToList();
                if (events.Count == 0) { st.Noise++; return new(HubVerdict.Noise, [], "чисто по балістиці/ракетах"); }
            }
            // Офіційне «🚀 Харків (Харківська обл.) ⏎ Загроза застосування високошвидкісних цілей».
            if (events.Count == 0 && OfficialFast.Match(clean) is { Success: true } of)
                events.Add(new ThreatEvent(ThreatKind.Ballistic, OblastHint(of.Groups["obl"].Value) ?? dflt,
                    of.Groups["place"].Value.Trim(), 1, null, clean, _ballFrom));
            if (ballisticText && events.All(e => e.City == null))
                return new(HubVerdict.Ballistic, [], clean.Replace("\n", " "));
            // «🚧🚀🤬Увага!!! Загроза ракет Х-59/Х-69 по Запоріжжю, Дніпропетровщині, Миколаївщині, Кривому Розі» (17.12 13:48
            // @zaborzp) — попередження, що можуть пустити, а не ракета над Запоріжжям (на карті стояла «Ракета (Х-59)»).
            if (!ballisticText && clean.Length < 250 && MissileThreatOnly.IsMatch(clean) && !MissileFlight.IsMatch(clean))
            { st.Noise++; return new(HubVerdict.Noise, [], "загроза пусків ракет (ще не летять)"); }
            bool bare = false;
            if (events.All(e => e.City == null && e.Toward == null))
            {
                var rd = RaionDrone.Matches(clean);
                if (ClearWord.IsMatch(clean) && clean.Length < 200)
                    return new(HubVerdict.AllClear, [], "відбій по району/громаді");
                if (rd.Count > 0)
                    events = rd.Select(m => new ThreatEvent(ThreatKind.Fpv, dflt, m.Groups[1].Value, 1, "дронова загроза", m.Value)).ToList();
                // «🔴 Прилуцький район — Повітряна тривога» — тривога, а не ціль у центрі району.
                else if ((AlertNotice.IsMatch(clean) || AlarmOnly.IsMatch(clean)) && clean.Length < 250)
                    return new(HubVerdict.Noise, [], "оголошення загрози/тривоги (є з офіційного API)");
                else if (src.Oblasts.Length > 0 && BareNames(clean, src, at) is { Count: > 0 } b)
                { events = b; bare = true; }
            }
            if (events.Count == 0)
            {
                if (AlarmOnly.IsMatch(clean)) return new(HubVerdict.Noise, [], "оголошення тривоги (є з офіційного API)");
                st.Noise++;
                return new(HubVerdict.Noise, [], "без цілі");
            }
            // «КАБ + бандеролі на Павлоград», «Дві бандеролі та КАБи» — обидва засоби, а не лише КАБ.
            if (Regex.IsMatch(clean, "бандерол", RegexOptions.IgnoreCase) && clean.Length < 200)
                events = events.SelectMany(e => e.Kind != ThreatKind.Kab ? new[] { e } : new[]
                {
                    e with { Count = 1 },
                    e with
                    {
                        Kind = ThreatKind.Missile, Extra = "бандероль",
                        Count = Regex.Match(clean, @"(\d{1,2})\s*[хx×]?\s+бандерол", RegexOptions.IgnoreCase) is { Success: true } bn ? int.Parse(bn.Groups[1].Value) : 1,
                    },
                }).ToList();

            var outp = new List<HubEvent>();
            var missed = new List<string>();
            int placed = 0;
            var perOblast = new Dictionary<string, (int items, int sum)>();
            void CountForList(string? obl, int count)
            {
                if (obl is null) return;
                var (items, sum) = perOblast.GetValueOrDefault(obl);
                perOblast[obl] = (items + 1, sum + Math.Max(1, count));
            }
            // «Сирець, Нивки, Лук'янівка», «Ірпінь, Буча» (київські канали, 28.11 17:00) — один дрон і місця
            // поруч, якими він летить, а не три цілі: з голого переліку в одному рядку без чисел беремо перше
            // місце, сусідні (≤6 км) відкидаємо. Списки-маркери (◼◻) і далекі місця — як і раніше, окремо.
            var cleanLines = clean.Split('\n');
            bool bulletList = Regex.IsMatch(clean, "[◼◻▪•▫■□]");
            var bareFirst = new Dictionary<int, (double lat, double lon)>();
            var placedCourse = new HashSet<string>();
            foreach (var ev in events)
            {
                (string name, double lat, double lon)? g;
                // «Реактивний від Березни» (міста не названо) — ціль зараз біля Березни. Але не
                // район пуску («з Курська», «з Криму») і не балістика/ракети (вони ще далеко).
                var phrase = ev.City ?? (ev.Kind is ThreatKind.Drone or ThreatKind.Target or ThreatKind.Fpv
                                         && ev.From is { } fr && LaunchSites.FromText(fr) is null ? fr : null);
                // «Сумщина циркони», «Полтавщина балістика» (7.10 03:15) — область і тип, без прийменника.
                if (phrase is null && ev.Toward is null && ev.Kind is ThreatKind.Missile or ThreatKind.Ballistic && clean.Length <= 60
                    && Regex.Match(clean, @"^\W*(\p{L}+(?:щина|ччина))\s+(?:\d+\s*х?\s*)?(?:циркон|балісти|онікс|ракет)\p{L}*\W*$", RegexOptions.IgnoreCase) is { Success: true } oz)
                    phrase = oz.Groups[1].Value;
                if (phrase is not null && Regex.Match(phrase, @"^(\p{L}+(?:щина|ччина))\s+(?:циркон|балісти|онікс)\p{L}*\W*$", RegexOptions.IgnoreCase) is { Success: true } oz2)
                    phrase = oz2.Groups[1].Value;
                // «2 циркона летить» — не місце; «Вектор Ніжин, циркон» — Ніжин; «цирконы по Киевской» — Київщина.
                if (phrase is not null && Regex.IsMatch(phrase, @"^(?:циркон|балісти|баллист|онікс|ракет)\p{L}*\W*$", RegexOptions.IgnoreCase)) continue;
                if (phrase is not null) phrase = Regex.Replace(phrase, @"^вектор\p{L}*\s+(?:на\s+)?(?=\p{L}{3})", "", RegexOptions.IgnoreCase);
                // «Крилаті ракети повз Сумщину в напрямку Полтави/області» (23.12 10:33) — область: над самою Полтавою ракет не було, а мітка
                // висіла там 19 хв і росла до ×4. Київ лишаємо Києвом.
                if (phrase is not null && ev.Kind == ThreatKind.Missile && Regex.IsMatch(ev.Raw, Regex.Escape(phrase.Split('/')[0].Trim()) + @"\s*/\s*област", RegexOptions.IgnoreCase)
                    && BigCity(phrase.Split('/')[0].Trim()) is { } cap && Capitals.FirstOrDefault(c => c.Value == cap.name && c.Value != "Київ").Key is { } capObl)
                    phrase = capObl + " область";
                // «Крилаті ракети Х-101 над Чернігівською областю в бік Київської» (23.12 10:46) — область, а не село Чернігівка під Запоріжжям.
                if (phrase is not null && Regex.IsMatch(phrase, @"^\p{L}+(?:ськ|цьк|зьк)(?:ою|ій|у|ої)\s+обл\p{L}*", RegexOptions.IgnoreCase)
                    && Geo.Oblasts.Values.Distinct().FirstOrDefault(v => v.StartsWith(Regex.Replace(phrase.Split(' ')[0], @"(?:ою|ій|у|ої)$", ""), StringComparison.OrdinalIgnoreCase)) is { } adjObl)
                    phrase = adjObl + " область";
                if (phrase is not null && RuOblAdj.Match(phrase) is { Success: true } roa) phrase = RuObl[roa.Groups[1].Value];
                if (bare && phrase is not null && RfSite.IsMatch(phrase)) continue;
                // «Повз Стародуб (БНР)» (22.12 23:32) — Брянщина, а не Старичі на Львівщині.
                if (phrase is not null && Regex.IsMatch(phrase, @"^(?:стародуб|новозибк|новозыбк|унеч)", RegexOptions.IgnoreCase)) continue;
                if (ev.City is null && ev.Toward is not null && ev.Oblast is not null && OblastGeo.PartPoint(ev.Oblast, ev.Side) is { } part)
                    // «на півночі Сумщини, курсом на Полтаву» — точка в цій частині області.
                    g = (OblastGeo.Region(part.lat, part.lon) + " (обл.)", part.lat, part.lon);
                else if (phrase is null) continue;
                else
                {
                    // «Зпр: Ще Реактив на ТОТ Веселе з Криму» — область з початку рядка поста.
                    var rawObl = Regex.Match(ev.Raw, @"^\W*([\p{L}'\-]{2,20})\s*:") is { Success: true } rh ? OblastHint(rh.Groups[1].Value) : null;
                    // «Крылатая ракета на Кочубеевку ⏎ Херсонской области» (17.12 13:51 @Nablydatel_Dozor): область — рядком
                    // ПІСЛЯ місця. Без неї Кочубеївка ставала полтавською (за 280 км), а «Казанку ⏎ Николаевской области» не знаходило.
                    if (rawObl is null && (ev.Oblast is null || src.Oblasts.Contains(ev.Oblast, StringComparer.OrdinalIgnoreCase)) && TailOblast(clean) is { } tob) rawObl = tob;
                    (string name, double lat, double lon)? near0 = null;
                    // «КР на Рожни, Київщина» (20.11 07:13), «на Лебедин, Сумщина» — область через кому після місця.
                    if (rawObl is null && ev.City is { Length: > 2 } ec0 && Regex.Match(clean, @"(" + Regex.Escape(ec0[..Math.Min(4, ec0.Length)]) + @"[\p{L}'’ʼ\-]*(?:\s+\p{Lu}[\p{L}'’ʼ\-]*)?)\s*,\s*(\p{Lu}[\p{L}'\-]+(?:щина|ччина|чина)|Волинь|Буковина|Закарпаття|Прикарпаття)(?!\p{L})") is { Success: true } cob
                        && cob.Groups[1].Value is var ecc && Geo.Canonical(cob.Groups[2].Value) is { } cobl)
                    {
                        rawObl = cobl;
                        if (PlaceFinder.FindIn(ecc, cobl) is null && Villages.Find(ecc, null, new[] { cobl }) is { } cv) near0 = cv;
                    }
                    // «3 бандеролі на місто» — місто, про яке канал щойно писав.
                    // «Запоріжжя, на місто до 4 бандеролей!» (16.12 16:02 @veselyy_pivden): парсер лишає «місто до 4 бандеролей» —
                    // це те саме «на місто», а не назва (ставило в Одесу, за 450 км).
                    var cityPhrase = Regex.Replace(Regex.Replace(phrase, @"\s*\([^)]*\)\s*", " ").Trim(), @"\s+(?:до\s+|ще\s+|понад\s+)?\d+(?:\s*[-–]\s*\d+)?\s*[хx]?\s*\p{L}*\W*$", "", RegexOptions.IgnoreCase);
                    // «Чернівці, ракета на місто від Кам'янця» (20.11 07:50 @veselyy_pivden) — ставило в Одесу.
                    cityPhrase = Regex.Replace(cityPhrase, @"^(міст[оауі]|город)\s+(?:від|з|із|зі|от|со|с|через|повз)\s+.*$", "$1", RegexOptions.IgnoreCase);
                    bool ofCity = Regex.IsMatch(cityPhrase, @"^(?:місто|город)\W*$", RegexOptions.IgnoreCase);
                    // «в напрямку міста», «над містом» — інші відмінки: місто з заголовка поста, якщо є.
                    bool cityWord = ofCity || Regex.IsMatch(cityPhrase, @"^(?:міст[ауі]|містом|город[ауе]|городом)\W*$", RegexOptions.IgnoreCase);
                    // Парсер лишає перше місце з «Вишневе/Пулини»; другий варіант теж потрібен.
                    if (ev.City is { Length: > 0 } ec && !RuOblAdj.IsMatch(ec) && Regex.Match(ev.Raw, Regex.Escape(ec) + @"(?:\s*/\s*[^/\n;,.()]+)+") is { Success: true } alts)
                        phrase = alts.Value;
                    // «Одеса, 6 бандеролей на місто!» — місто названо тут же, на початку поста.
                    // «Кривий Ріг червоний 🟥. В укриття, зі сходу ракета на місто» (@dnipro_alerts, 11.12 10:32) — Кривий Ріг, а не Дніпро.
                    if (cityWord && Regex.Match(ev.Raw, @"^\W*(\p{Lu}[\p{L}'’ʼ\-]{2,}(?:\s+\p{Lu}[\p{L}'’ʼ\-]+){0,2})\s*(?:[,:!—–-]|\s+(?:червон|жовт|вибух|гучно|увага|тривог)\p{L}*)") is { Success: true } head
                        && Locate(head.Groups[1].Value, rawObl ?? ev.Oblast, src, bare, out bool headName) is { } hg && headName)
                        g = hg;
                    // «🏍 Чернігів: Реактивний БпЛА в напрямку міста», «Суми - вибухи. Ще БПЛА над містом».
                    // «Синельникове, Дніпропетровщина ⏎ Зала над містом» (25.12 13:02 @shahedradar) — Синельникове, а не «Шахед» над Києвом.
                    else if (cityWord && Regex.Match(clean, @"^\W*(\p{Lu}[\p{L}'’ʼ\- ]{2,24}?),\s*(\p{Lu}\p{L}+(?:щина|ччина))\s*\n") is { Success: true } ho
                             && Geo.Canonical(ho.Groups[2].Value) is { } hob && PlaceFinder.FindIn(ho.Groups[1].Value, hob) is { } hp) g = hp;
                    else if (cityWord && HeadCity(clean) is { } hc) g = hc;
                    // Міський канал: «Швидкісна на МІСТО‼️» (@monitor1654), «Цель на город» (@cxidua) — це Харків, навіть якщо
                    // щойно писали про шахед біля Берестина (5.12 11:46: ракету на Харків поставило в Берестин).
                    else if (ofCity && HomeCity.TryGetValue(src.User, out var home) && Locate(home, null, src, false, out _) is { } hm)
                        g = hm;
                    else if (ofCity && _lastPlaced.TryGetValue(src.User, out var lastP) && at - lastP.at <= StatusTtl)
                        g = (lastP.place, lastP.pos.lat, lastP.pos.lon);
                    else
                    {
                        // «Х-101 повз Березну на Чернігів» від каналу без області: Березна — біля Чернігова
                        // (Чернігівщина), а не Березне на Рівненщині.
                        var near = rawObl ?? ev.Oblast ?? (src.Oblasts.Length == 0 && ev.Toward is { } tw0
                            && (ThreatGeo.Resolve(tw0) ?? PlaceFinder.Unique(tw0)) is { } tg ? Geo.Canonical(OblastGeo.Region(tg.lat, tg.lon)) : null);
                        // «Балістика через Київ на Вишневе/Борщагівки» (7.10 03:14 @veselyy_pivden) — Вишневе під Києвом, а не село на
                        // Одещині (канал південний): тезку шукаємо біля міста, через яке / повз яке летить.
                        if (Regex.Match(ev.Raw, @"(?<!\p{L})(?:через|повз|мимо)\s+(\p{Lu}[\p{L}'’ʼ\-]+)\s+(?:на|у|в)\s+", RegexOptions.None) is { Success: true } via
                            && !phrase.StartsWith(via.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && BigCity(via.Groups[1].Value) is { } vc
                            && Geo.Canonical(OblastGeo.Region(vc.lat, vc.lon)) is var vr && (vc.name == "Київ" ? "Київська" : vr) is { } vo
                            && PlaceFinder.FindIn(phrase.Split('/')[0].Trim(), vo) is { } vg && ThreatGeo.Km((vg.lat, vg.lon), (vc.lat, vc.lon)) <= 90)
                            near = vo;
                        // «до Трипілля/Українки/Києва» — усі варіанти поруч: Українка під Києвом, а не село на Херсонщині.
                        else if (rawObl is null && phrase.Contains('/') && phrase.Split('/').Select(x => BigCity(x.Trim())).FirstOrDefault(x => x is not null) is { } ac
                                 && PlaceFinder.FindIn(phrase.Split('/')[0].Trim(), ac.name == "Київ" ? "Київська" : Geo.Canonical(OblastGeo.Region(ac.lat, ac.lon)) ?? "") is { } ag
                                 && ThreatGeo.Km((ag.lat, ag.lon), (ac.lat, ac.lon)) <= 90)
                            near = ac.name == "Київ" ? "Київська" : Geo.Canonical(OblastGeo.Region(ac.lat, ac.lon));
                        bool hadName = true;
                        g = near0 ?? Locate(phrase, near, src, bare, out hadName);
                        // «повз Юріївку на Перещепине»: Юріївки нема в довіднику — тоді хоч Перещепине, як раніше.
                        if (g is null && ev.Fallback is { } fb0 && (Regex.Match(ev.Raw, Regex.Escape(fb0) + @"(?:\s*/\s*[^/\n;,.()]+)+") is { Success: true } fa ? fa.Value : fb0) is var fb
                            && Locate(fb, rawObl ?? ev.Oblast, src, bare, out bool fbName) is { } fg && fbName)
                        { g = fg; phrase = fb; hadName = true; }
                        // «Реактивний на Новокодацький район Дніпра», «на Покровський ЖМ Дніпра» — район міста.
                        if (g is null && hadName && Regex.Match(phrase, @"(?:район|ж/?м|масив|мікрорайон|мкр\.?|м-н)\s+(\p{Lu}[\p{L}'’ʼ\-]{2,})\W*$", RegexOptions.IgnoreCase) is { Success: true } dm
                            && BigCity(dm.Groups[1].Value) is { } dc) g = dc;
                        // «Київ: ⏎ Реактивний курсом на Лісовий масив», «Суми: … повз Зелений Гай», «Харьков. ⏎ БпЛА над
                        // Эпицентром»: місця нема в довіднику, але пост — про велике місто з заголовка.
                        if (g is null && hadName && HeadCity(clean) is { } hc2) g = hc2;
                        if (!hadName) continue; // «Збили», «Транзит», «Центр» — статус, а не місце
                    }
                }
                // «Реактивний БпЛА на Житомирщині, курсом на Нову Борову», «з Київщини - на Житомирщину, курсом на Нову Борову»
                // (18.12 09:04 @kpszsu): область — лише де він зараз, а «курсом на» — точне місце; ставимо туди, а не в центр області.
                if (g is { } go && go.name.EndsWith("(обл.)", StringComparison.Ordinal)
                    && Regex.Match(ev.Raw, @"(?:курсом|курс|у\s+напрямку|в\s+напрямку|у\s+бік|в\s+бік)\s+(?:на\s+)?(\p{Lu}[\p{L}'’ʼ\-]+(?:\s+\p{Lu}[\p{L}'’ʼ\-]+)?)") is { Success: true } cm
                    && Geo.Canonical(cm.Groups[1].Value) is null && !Regex.IsMatch(cm.Groups[1].Value, @"(?:ськ|цьк|зьк)(?:ої|ій|ою)$|щин\p{L}*$|ччин\p{L}*$", RegexOptions.IgnoreCase)
                    && !Regex.IsMatch(ev.Raw[(cm.Index + cm.Length)..], (cm.Groups[1].Value.StartsWith("Ки") ? @"^\s*(?:та|і|й|,)?" : @"^\s*(?:та|і|й|,|/)?") + @"\s*(?:\p{L}+\s+)?(?:област|обл\b)", RegexOptions.IgnoreCase)
                    && Locate(cm.Groups[1].Value, null, src, false, out bool cmName) is { } cg2 && cmName && !cg2.name.EndsWith("(обл.)", StringComparison.Ordinal))
                {
                    if (placedCourse.Contains(cg2.name)) continue;
                    placedCourse.Add(cg2.name);
                    g = cg2;
                }
                if (g is not { } gp)
                {
                    st.Unplaced++; missed.Add(phrase ?? ev.Toward ?? "?");
                    // «Ракета в Чернігівську» (@monikppy, 12.12 10:54): місця не знайшли, але тип названо — наступне «На Наливайківку»
                    // цього каналу — про ракету, а не про реактивний із зведення 10:52 (на карті вийшов «Реактивний шахед»).
                    if (ev.Kind is ThreatKind.Missile or ThreatKind.Drone) RememberKind(src.User, ev.Kind, ev.Extra, at);
                    if (ev.Kind is ThreatKind.Drone or ThreatKind.Target) CountForList(ev.Oblast, ev.Count);
                    continue;
                }
                placed++;
                var pos = (gp.lat, gp.lon);
                if (bare && !bulletList && ev.Count <= 1 && ev.Raw.Trim() is { Length: > 0 } seg
                    && Array.FindIndex(cleanLines, l => l.Contains(seg)) is var li and >= 0
                    && !Regex.IsMatch(cleanLines[li], @"(?:^|[,;]\s*)\d")) // «1 Троєщина, 1 Вишгород» — окремі
                {
                    if (bareFirst.TryGetValue(li, out var bf) && ThreatGeo.Km(bf, pos) <= 6) continue;
                    bareFirst.TryAdd(li, pos);
                }
                var placeObl = Geo.Canonical(OblastGeo.Region(gp.lat, gp.lon)) ?? ev.Oblast;
                if (ev.Kind is ThreatKind.Drone or ThreatKind.Target) CountForList(placeObl, ev.Count);
                var kind = ev.Kind;
                var extra = ev.Extra;
                // «Невстановлена ціль біля Нововоронцовки» — саме «ціль», а не ракета за замовчуванням (23.12 11:23: на карті «Х-22»).
                if (kind == ThreatKind.Missile && !RocketSaid.IsMatch(clean) && Regex.IsMatch(ev.Raw, @"(?:невстановлен|невизначен|невідом|неизвестн|як(?:а|і)сь|какая-то)\p{L}*\s+(?:ціл|цел|тип)|(?:ціл|цел)\p{L}*\s+(?:як(?:а|і)сь|какая-то)", RegexOptions.IgnoreCase))
                { kind = ThreatKind.Target; extra = null; }
                ThreatKind DroneCtx() => _ctxDrone.TryGetValue(src.User, out var cd) && at - cd < TimeSpan.FromMinutes(25) ? ThreatKind.Drone : ThreatKind.Target;
                // Голе «Дальник», «1 Ставкове ⏎ 1 Більськ»: тип BareNames узяв із контексту каналу.
                if (bare && kind == ThreatKind.Missile && !RocketSaid.IsMatch(clean) && WeaponCatalog.Match(clean) is null && !text.Contains("🚀") && RocketCtxFar(src, pos, at))
                { kind = DroneCtx(); extra = null; }
                // «Городня/Сновськ 2» (26.12 00:10 @taktychna_rukavuchkaa) посеред балістики на Київ, а за хвилину до того інші писали «2 реактивні
                // над Городнею» — це вони, а не крилата ракета, що 4 хв стоїть над Городнею.
                // Лише з кількістю в кінці й без ракет поруч за 15 хв; саму назву не чіпаємо: «Бобровиця ⏎ Повторює курс попереднього» 14.12 була балістикою.
                if (bare && Regex.IsMatch(clean, @"(?<!\d)\d{1,2}\s*$") && kind == ThreatKind.Missile && !RocketSaid.IsMatch(clean) && WeaponCatalog.Match(clean) is null && !text.Contains("🚀")
                    && _clusters.Values.Any(x => x.Ev?.Kind == ThreatKind.Drone && at - x.Last <= TimeSpan.FromMinutes(8) && ThreatGeo.Km(x.Pos, pos) <= 15)
                    && !_clusters.Values.Any(x => x.Ev?.Kind is ThreatKind.Missile or ThreatKind.Ballistic && at - x.Last <= TimeSpan.FromMinutes(15) && ThreatGeo.Km(x.Pos, pos) <= 60))
                { kind = ThreatKind.Drone; extra = null; }
                // Канал сам назвав інший тип («КАБи пролітають Запасне…», «Реактив пройшов Адріанівку») — його «щойно про балістику»
                // скінчилось (14.12 14:33 «Повз Комишуваху на Оленівку» після «Швидкісна на Біленьке» ставало балістикою).
                if (ev.Kind is ThreatKind.Kab or ThreatKind.Drone) _ballCh.Remove(src.User);
                if (kind == ThreatKind.Target && DroneWord.IsMatch(ev.Raw)) kind = ThreatKind.Drone;
                // Тип названо в заголовку ЦЬОГО поста («Найближчі до міста реактивний БПЛА: ▪️1 на Мерефу»,
                // «◦ Ударний Бп 1 грп.») — він важливіший за ракету/КАБ з попереднього поста каналу
                // (17.11: шахеди на Мерефу/Коротич/Пісочин ставали ракетою й КАБами).
                else if (kind == ThreatKind.Target && DroneWord.IsMatch(clean) && !RocketWord.IsMatch(clean)
                         || ev.Kind == ThreatKind.Target && kind == ThreatKind.Target && ManyPlaces(events) && !RocketWord.IsMatch(clean)
                            && CtxKind(src.User, ev.Raw, at) is { kind: ThreatKind.Missile or ThreatKind.Kab or ThreatKind.Ballistic })
                    // Великий список «8 на Хмільницю, 4 на Гончарівське, 2 повз Дніпровське» без слова «ракета» —
                    // це рій дронів, а не ракети з минулого поста.
                    kind = DroneWord.IsMatch(clean) ? ThreatKind.Drone : ThreatKind.Target;
                else if (kind == ThreatKind.Target && CtxKind(src.User, ev.Raw, at) is { } cx)
                {
                    if (cx.kind == ThreatKind.Missile && !RocketSaid.IsMatch(clean) && !text.Contains("🚀") && RocketCtxFar(src, pos, at)) kind = DroneCtx();
                    else { kind = cx.kind; extra ??= cx.extra; }
                }
                // «Онікси на Київ» (23.12 08:54, один канал) — з Криму вони туди не дістають (≤ 500 км): усі інші писали «балістика», а на
                // карті хвиля балістики летіла «Оніксом» на 2600 км/г і висіла до 09:02.
                if (kind == ThreatKind.Missile && Regex.IsMatch(extra ?? "", @"онікс|оникс", RegexOptions.IgnoreCase) && !clean.Contains("циркон", StringComparison.OrdinalIgnoreCase)
                    && ThreatGeo.Km((45.3, 32.9), pos) > 500)
                { kind = ThreatKind.Ballistic; extra = null; }
                // Щойно (≤4 хв) балістика ЛЕТІЛА на місто («Балістика на Дніпро»): «Ціль на Дніпро», «Запоріжжя Ціль!», «Ракета
                // на Днепр», а від каналу, що сам щойно писав про неї, і просто «Вільнянськ», «Дніпро!» — це вона, а не крилата/шахед
                // із контексту каналу (15.12 20:25–20:28: балістика з Таганрога на Дніпро стала «Ракета (крилата)» ×2 і «Шахед»).
                // Лише «загроза балістики» / «Крим балістика» (13.12 21:09–21:24) — ні: тоді над Дніпром кружляли реактивні шахеди.
                _ballPts.RemoveAll(b => at - b.at > TimeSpan.FromMinutes(5));
                bool ballFly = recentBall && !CruiseNear(pos, at) && BallNear(pos, at, 120);
                // Х-22/Х-32 — теж не «крилаті поруч»: «Х-32 на Бровари» (11.12 00:00) робила балістику по Києву крилатими на 800 км/г.
                if (ev.Kind == ThreatKind.Missile && Cruise.IsMatch(Kh22Name.Replace(HyperName.Replace(clean, " "), " "))) _cruisePts.Add((pos, at));
                if (ballFly && kind is ThreatKind.Missile or ThreatKind.Target or ThreatKind.Drone
                    && (ev.Kind is ThreatKind.Missile or ThreatKind.Target or ThreatKind.Unknown || bare)
                    && !DroneWord.IsMatch(clean) && !Cruise.IsMatch(clean) && !(extra ?? "").StartsWith("РСЗВ", StringComparison.OrdinalIgnoreCase))
                {
                    // «🚀 повз Бобровицю на Київщину» (15.12 21:21 @horizon_of_war_Official) — ракета, а не «ціль» на 250 км/г.
                    bool said = kind == ThreatKind.Missile && ev.Kind == ThreatKind.Missile
                                || (TargetWord.IsMatch(clean) || text.Contains("🚀")) && kind != ThreatKind.Drone;
                    if (said
                        || BallNear(pos, at, 50)
                           && (kind == ThreatKind.Missile // тип із контексту «2х Циркони»: «Далі … вектор і на Вишгород» (14.10 04:53)
                               || _ballCh.TryGetValue(src.User, out var bch) && at - bch < TimeSpan.FromMinutes(5)
                               // «БРОВАРИ», «ДВРЗ», «ТЕЦ-6» (11.12 00:00 @kyiv_airdef) посеред залпу — ≥3 «балістика на Київ» за хвилину
                               // поруч, а сам канал типу не назвав: це ракета, а не «Ціль» 250 км/г, що висить ще 10 хв.
                               || bare && kind == ThreatKind.Target
                                  && _ballPts.Count(b => at >= b.at && at - b.at <= TimeSpan.FromMinutes(1) && ThreatGeo.Km(b.pos, pos) <= 30) >= 3
                               // Голе «Дніпро!» за пів хвилини після «Загроза балістики (таганрог)» того ж каналу.
                               || bare && _ballThreatCh.TryGetValue(src.User, out var btc) && at - btc < TimeSpan.FromMinutes(2)))
                    {
                        kind = ThreatKind.Ballistic; extra = null;
                        if (said) _ballCh[src.User] = at; // «Ракета на Днепр», а за пів хвилини «Еще 1 на Днепр»
                    }
                }
                else if (ev.Kind == ThreatKind.Ballistic)
                {
                    _ballCh[src.User] = at; // «Балістика на Дніпро»
                    // «Цілі на Дніпропетровщині» — центр області, а не куди летить (15.12 21:52 запорізькі «Заводи» ставали балістикою).
                    // Офіційне «Загроза застосування високошвидкісних цілей» — це й Х-59/Х-31 із Су-34 (14.12 22:52 Запоріжжя),
                    // тож «Ракета на Запоріжжя» після нього балістикою не робимо.
                    if (!gp.name.EndsWith("(обл.)", StringComparison.Ordinal) && !OfficialFast.IsMatch(clean)) _ballPts.Add((pos, at));
                }
                if (ev.Kind == ThreatKind.Missile && HyperName.IsMatch(ev.Extra ?? "") && !gp.name.EndsWith("(обл.)", StringComparison.Ordinal))
                { _ballPts.Add((pos, at)); _ballCh[src.User] = at; }
                // «Далее Мерефа» без типу, а контексту дрона нема — краще «ціль», ніж вигаданий КАБ.
                if (kind == ThreatKind.Kab && ev.Kind != ThreatKind.Kab && Continue.IsMatch(ev.Raw)) kind = ThreatKind.Target;
                // КАБ, успадкований з попереднього поста, — лише поруч із тим місцем: «Запоріжжя КАБи!!»,
                // а за хвилину «на Васильків» — це вже інша ціль (2026-11-07: «КАБ» на Київщині).
                if (kind == ThreatKind.Kab && ev.Kind != ThreatKind.Kab
                    && !(_lastPlaced.TryGetValue(src.User, out var kp) && kp.kind == ThreatKind.Kab && ThreatGeo.Km(kp.pos, pos) <= 120))
                    kind = ThreatKind.Target;
                // КАБ туди, куди він не долітає (тил), — помилка розбору, а не КАБ.
                if (kind == ThreatKind.Kab && !AviationFeed.KabPlausible(gp.lat, gp.lon)) kind = ThreatKind.Target;
                RememberKind(src.User, kind, extra, at);
                _lastPlaced[src.User] = (gp.name, pos, kind, at);
                st.Threats++;

                // Дрони/«ціль» в одному місці — одна ціль; ракети/КАБ — окремо.
                var group = kind is ThreatKind.Drone or ThreatKind.Target ? "air" : kind.ToString();
                var key = $"{group}|{gp.name}";
                bool isNew = !_clusters.TryGetValue(key, out var c);
                if (isNew)
                {
                    c = new Cluster { Key = key, Place = gp.name, Pos = pos, First = at };
                    _clusters[key] = c;
                    st.First++;
                }
                c!.Last = at;
                var w = SourceCatalog.Weight(src, placeObl);
                bool newSrc = !c.Votes.ContainsKey(src.User);
                c.Votes[src.User] = Math.Max(c.Votes.GetValueOrDefault(src.User), w);
                // Новіше точне число заміняє старе («8 на Лубни» → «4 на Лубни»); без числа — не зменшує.
                // Понад 60 в одному місці не буває: це висота («1800м на Вербове»), підсумок
                // («173 безпілотники знищено над Запоріжжям») чи номер — рахуємо як одну ціль.
                var evCount = ev.Count > MaxPlaceCount ? 1 : ev.Count;
                c.MaxCount = evCount > 1 ? evCount : Math.Max(Math.Min(c.MaxCount, MaxPlaceCount), evCount);
                // Тип: конкретніший перемагає «ціль».
                var prevKind = c.Ev?.Kind ?? ThreatKind.Target;
                var bestKind = prevKind == ThreatKind.Target ? kind : prevKind;
                // «Ціль» + відомо, що це (реакт.) шахед → це дрон.
                if (bestKind == ThreatKind.Target && (extra ?? c.Ev?.Extra ?? "").Contains("шахед", StringComparison.OrdinalIgnoreCase))
                    bestKind = ThreatKind.Drone;
                // Курс і висота з ЦЬОГО поста («повз Турбів, курсом на Стрижавку») — трекеру для стрілки
                // й «куди летить». Раніше хаб їх губив, і курс ПС ЗСУ на карту не потрапляв.
                // «Циркон» / «Кинджал» / «Іскандер» долітає за 1–3 хв — назву не успадковуємо наступним постам про це місце:
                // 5.12 08:28 «Циркон на Канів», а потім півгодини всі «КР на Канів», «Ракета курсом на Новоархангельськ»
                // ставали «Цирконом» і зливалися з ним.
                var keepExtra = c.Ev?.Extra is { } ce && !ThreatTracker.IsHyper(ce) ? ce : null;
                c.Ev = new ThreatEvent(bestKind, placeObl ?? ev.Oblast, gp.name, c.MaxCount, extra ?? keepExtra, ev.Raw, ev.From ?? c.Ev?.From)
                { Toward = ev.Toward, Side = ev.Side, Alt = ev.Alt, Source = src.User };

                // Балістика летить 1–3 хв, крилата (бандероль) — ~13 км щохвилини: друге джерело чекати нема коли.
                // Лише коли ракету названо в цьому ж рядку, а не успадковано з попереднього поста каналу.
                bool nowConfirmed = c.Score >= 0.8 || c.Votes.Count >= 2 || bestKind == ThreatKind.Ballistic
                                    || (kind == ThreatKind.Missile && ev.Kind == ThreatKind.Missile);
                if (nowConfirmed)
                {
                    bool fresh = !c.Confirmed;
                    c.Confirmed = true;
                    st.Confirmed++;
                    // Не засипаємо трекер дублікатами: оновлення раз на 20 с або при новому джерелі.
                    if (fresh || newSrc || at - c.LastEmit > TimeSpan.FromSeconds(20))
                    {
                        c.LastEmit = at;
                        outp.Add(new HubEvent(c.Ev, c.Pos, c.Place, c.Votes.Keys.ToList(), fresh));
                    }
                }
            }
            // Від трьох рядків по області — це зведення каналу: скільки бортів там зараз за його даними.
            foreach (var (obl, (items, sum)) in perOblast)
                if (items >= 3) _lists.Add((obl, sum, at));
            if (perOblast.Values.Sum(v => v.items) >= 5 && at > _lastList) _lastList = at;
            // Балістику не вдалось прив'язати до місця — лишається попередженням (пуш «в укриття»).
            if (placed == 0 && ballisticText)
                return new(HubVerdict.Ballistic, [], clean.Replace("\n", " "));
            if (placed == 0 && missed.Count == 0)
            { st.Noise++; return new(HubVerdict.Noise, [], "без місця"); }
            if (placed == 0) return new(HubVerdict.Unplaced, [], "місце не знайдено: " + string.Join(" | ", missed));
            return new(outp.Count > 0 ? HubVerdict.Confirmed : HubVerdict.Pending, outp,
                outp.Count > 0 ? "" : "чекаю підтвердження");
        }
    }

    /// Коли вийшло останнє велике зведення каналів (від 5 рядків із місцями).
    public DateTime LastListAt { get { lock (_gate) return _lastList; } }

    /// Скільки бортів у кожній області за найповнішим свіжим зведенням каналів (стеля для суми ×N).
    public Dictionary<string, int> ListCaps(DateTime now)
    {
        lock (_gate)
        {
            _lists.RemoveAll(l => now - l.at > ListTtl);
            return _lists.GroupBy(l => l.obl).ToDictionary(g => g.Key, g => g.Max(l => l.sum));
        }
    }

    /// Коли по кожній області виходило останнє зведення (≥3 рядки про неї в одному пості).
    /// Зведення по Київщині не каже нічого про шахеди на Волині — тому час окремо для області.
    public Dictionary<string, DateTime> ListTimes(DateTime now)
    {
        lock (_gate)
        {
            _lists.RemoveAll(l => now - l.at > ListTtl);
            return _lists.GroupBy(l => l.obl).ToDictionary(g => g.Key, g => g.Max(l => l.at));
        }
    }

    /// Джерела, що бачили ціль у цьому місці (для «підтверджено N»).
    public IReadOnlyList<string> SourcesFor(string place)
    {
        lock (_gate)
            return _clusters.Values.Where(c => c.Place == place).SelectMany(c => c.Votes.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    void Expire(DateTime now)
    {
        foreach (var k in _clusters.Where(p => now - p.Value.Last > Window).Select(p => p.Key).ToList())
            _clusters.Remove(k);
    }

    // Рівень тривоги, а не ціль: «Камʼянське 🟨 ⏎ Дніпро 🟧», «Самар червоний 🟥», «Кам'янське світлішаємо» (@dnipro_alerts,
    // 29–30.11: «ціль» у центрі міста щоразу, як змінювався колір). Пост лише з таких рядків — шум; поруч зі справжнім
    // рядком («Дніпро 🟥 ⏎ Всі три на місто») вони лишаються: дають місто для «на місто».
    // Квадрати — пари сурогатів: лише альтернацією, не класом [..] (клас ловив би будь-яке емодзі: 🟢, 💥, 🚨).
    const string LevelSq = @"(?:🟥|🟧|🟨|🟩)";
    const string LevelColor = @"(?:червоний|червона|червоне|помаранчевий|жовтогарячий|жовтий|зелений|красный|оранжевый|желтый)";
    static readonly Regex LevelLine = new(
        @"^\W*\p{Lu}[\p{L}'’ʼ\-]+(?:\s+\p{Lu}[\p{L}'’ʼ\-]+)?\s*(?:та\s+навколо\s*)?[-–—]?\s*"
        + @"(?:" + LevelColor + @"(?:\s+(?:знов|знову|ще|тимчасово))*(?:\s*" + LevelSq + @")*|(?:знов|знову|ще|тимчасово)?\s*" + LevelSq + @"+|(?:тимчасово\s+)?світлішаєм?о?)\s*\.?\s*$",
        RegexOptions.IgnoreCase);
    static bool LevelOnly(string text)
    {
        var ls = text.Replace("\r", "").Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !SigLine.IsMatch(l) && !Regex.IsMatch(l, @"^[\p{So}\p{Cs}\p{P}\s‍ㅤ]+$")).ToList();
        // «Дніпро помаранчевий 🟧 ⏎ Дорозвідка» — колір і дорозвідка, цілі ще не названо.
        // Червоний — пряма загроза місту (дрон летить туди): лишається ціллю, як і було.
        if (ls.Any(l => Regex.IsMatch(l, @"🟥|червон|красн", RegexOptions.IgnoreCase))) return false;
        return ls.Count > 0 && ls.Any(l => LevelLine.IsMatch(l))
            && ls.All(l => LevelLine.IsMatch(l) || Regex.IsMatch(l, @"^\W*(?:дорозвідк|доразведк|без\s+загроз)\p{L}*\W*$", RegexOptions.IgnoreCase));
    }

    // Прибрати підписи/емодзі-рамки, лишити суть.
    public static string Clean(string text)
    {
        var lines = text.Replace("\r", "").Replace("🛵", " шахед ")
            .Split('\n') // 🛵 — «мопед», тобто шахед
            // «Крилата ракета на Кривий ріг», «возле Кривого рога» (17.12 14:01 @cherkasy_nebbo, @kremen_sv): «ріг» з малої —
            // друге слово губилось, і «Кривий» ставало селом Кривуші на Полтавщині.
            .Select(l => Regex.Replace(l, @"(?<!\p{L})крив(?:ий|ой|ого|ому|ым|им|ом)\s+р(?:[іо]г|ога|огу|огом|озі|оге)(?!\p{L})",
                "Кривий Ріг", RegexOptions.IgnoreCase)) // відмінки двослівної назви пошук не знає — називний
            // «Бандероль повз Запоріжжя на Криворіжжя» (20.12 @raketa_trevoga) — Кривий Ріг, а не село Криворіжжя на Донеччині.
            .Select(l => Regex.Replace(l, @"(?<!\p{L})криворіжж\p{L}*", "Кривий Ріг", RegexOptions.IgnoreCase))
            // «курсом на Криворізький р-н» (20.12 18:52 @ny_i_dnipro) — «р-н» = район (ставало селом Криворізьке).
            .Select(l => Regex.Replace(l, @"(?<=\p{L}(?:ськ|цьк|зьк|ськ)(?:ий|ого|ому|им)\s+)р-н(?!\p{L})", "район", RegexOptions.IgnoreCase))
            // @radar_top_ua: «🚀→Кривий Ріг» — ракета (дрони в нього ✈️). Але «Ще КАБи🚀→Запоріжжя/р-н», «КАБ 🚀→Затока» — КАБи
            // (14.12 22:53 «ракета» поруч робила з них балістику / ціль).
            .Select(l => l.Replace("🚀→", Regex.IsMatch(l, @"(?<!\p{L})(?:каб|умпб|авіабомб|бомб)", RegexOptions.IgnoreCase) ? "→ " : "ракета → "))
            // «Харків (Харківщина) 1х Ракета курсом на вас ‼️» (16.12 08:54 @UkraineRadar_24_7) — ракета на Харків.
            .Select(l => Regex.Replace(l, @"^\W*(?<p>\p{Lu}[\p{L}'’ʼ\-]+(?:\s\p{Lu}[\p{L}'’ʼ\-]+)?)\s*\((?<o>[^)]{4,30})\)\s*(?<k>[^\n]{3,40}?)\s+(?:курсом|летить)\s+на\s+вас\b",
                m => $"{m.Groups["k"].Value} курсом на {m.Groups["p"].Value} ({m.Groups["o"].Value})", RegexOptions.IgnoreCase))
            // «🟥🟥Київський район 🚀 на місто» (16.12 08:54 @kharkov_media) — ракета на місто, а не «ціль» на 250 км/г.
            .Select(l => Regex.IsMatch(l, @"ракет|(?<!\p{L})(?:каб|умпб|авіабомб|бомб)", RegexOptions.IgnoreCase) ? l
                : Regex.Replace(l, @"🚀\s*(?=(?:на|в|у|курсом|у\s+бік|в\s+бік)\s)", " ракета "))
            // Підпис у тому ж рядку, що й суть (репост-картинка: переносів нема): «Далее Первомайский ⚠️  ⚠️ TLK MAP ALERTS 📷
            // TlkInst 🎞 Канал со стримами», «🟧По реактивным  1 на Мерефу  1 на Волчанск   ✅ Підпишись на СХІD» — відрізаємо
            // підпис, а не весь рядок (18.12 09:02 @tlknewsua: Первомайський зник з карти).
            .Select(l => FooterTail.Match(l) is { Success: true, Index: > 3 } ft && Regex.IsMatch(l[..ft.Index], @"\p{L}{3}") ? l[..ft.Index] : l)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !SigLine.IsMatch(l) && !Regex.IsMatch(l, @"^[\p{So}\p{Cs}\p{P}\s‍ㅤ]+$"))
            .Select(l => Regex.Replace(l, @"^[\p{So}\p{Cs}️‍⚠‼️❗️🔴🟡🟠🟥🟧\s]+", "").Trim())
            // Емодзі й невидимі символи всередині й наприкінці: «Далее Бавария⚠️», «Локомотив‼️».
            // Маркери списків (◼◻▪■, блок U+25A0–25FF) лишаються — за ними BareNames впізнає список.
            .Select(l => Regex.Replace(l, @"(?![■-◿])[\p{So}\p{Cs}\p{Cf}︎️⃣‼⁉]+", " "))
            .Select(l => Regex.Replace(l, @"\s{2,}", " ").Trim())
            // «Київ - реактивний БпЛА над містом. (Жуляни)» (@kpszsu, 28.11 17:09) — район у дужках після крапки
            // той самий, що й «над містом (Святошин)»: без крапки, інакше лишався центр Києва.
            .Select(l => Regex.Replace(l, @"(?<=\p{L})\.\s*(?=\(\p{Lu}[^()]{2,40}\)\W*$)", " "))
            .Where(l => l.Length > 0);
        return string.Join("\n", lines).Trim();
    }

    // ── місце з фрази ───────────────────────────────────────────────────────
    // Монітори пишуть місце як завгодно: «Далі Федорівка», «на півночі від н.п. Буялик на Одещині»,
    // «Лідне/Пісочин», «Вишгород (Київська обл.)», «Зпр: Водяне», «Червоногригор. ТГ»,
    // «Новые Дома», «2500-2700м Спасское». Тут — варіанти назви по черзі, до першого знайденого.

    // Скорочення @nikalert: «Зпр:», «Мгнц:», «Хрсн:», «Dнпр:».
    static readonly Dictionary<string, string> AbbrOblast = new(StringComparer.OrdinalIgnoreCase)
    {
        ["зпр"] = "Запорізька", ["зп"] = "Запорізька", ["мгнц"] = "Дніпропетровська", ["нкп"] = "Дніпропетровська",
        ["днпр"] = "Дніпропетровська", ["dнпр"] = "Дніпропетровська", ["хрсн"] = "Херсонська",
    };

    /// «Київська обл.», «Франківська», «Миколаївщина», «Зпр» → канонічна область (або null).
    static string? OblastHint(string w)
    {
        w = w.Trim().TrimEnd('.', ':', ' ');
        if (w.Length < 2) return null;
        if (Geo.Canonical(w) is { } c) return c;
        if (AbbrOblast.TryGetValue(w, out var a)) return a;
        var adj = Regex.Replace(w, @"\s*(?:обл\.?|область|області)$", "", RegexOptions.IgnoreCase).Trim();
        if (adj.Length < 4) return null;
        return Geo.Oblasts.Values.Distinct().FirstOrDefault(v => v.Equals(adj, StringComparison.OrdinalIgnoreCase)
                                                             || v.EndsWith("-" + adj, StringComparison.OrdinalIgnoreCase));
    }

    // Слова перед назвою: напрямки, прийменники, «н.п.», дієслова руху.
    static readonly Regex LeadWord = new(
        @"^(?:далі|далее|дальше|потім|знову|опять|снова|ще|і|и|та|на|в|у|до|над|под|під|біля|возле|около|поблизу|неподалік|недалеко|навпроти|напротив|повз|мимо|через|бік|сторону|напрямку|направлении|напрямок|курс|курсом|сектор|районі|районе|район|р-ні|р-н|н\.п|нп|с|смт|м|сел|село|селище|місто|мікрорайоні|мікрорайону|мікрорайон|микрорайон|масив|околиці|околицях|краю|підльоті|траса|трасі|трасу|проходить|пройшов|проходит|прошел|розворот|повернув|повертає|пішов|йде|іде|летить|летит|рух|рухається|змістилась|змістився|заходить|залітає|залетів|від|із|з|зі|межі|кордоні|тот|\w+(?:ніше|нее)|півночі|півдні|сході|заході|центрі)$",
        RegexOptions.IgnoreCase);
    // Засоби й службові слова — не частина назви (розривають «Кушугум Балабине ФПВ»).
    static readonly Regex NotName = new(
        @"^(?:бпла|бп|рбпла|дрон\w*|шахед\w*|шахід\w*|шохєд\w*|шаболд\w*|шабол\w*|герань\w*|геран\w*|молні\w*|ланцет\w*|фпв|fpv|каб\w*|ракет\w*|крилат\w*|кр|груп\w*|грп\w*|бандерол\w*|реактив\w*|мопед\w*|італмас\w*|ціл[ьі]\w*|розвід\w*|ударн\w*|звич\w*|р|тг|отг|обл|область|області|район|р-н"
        + @"|центр|центрі|центру|центр\w+ села|загроз\w*|угроз\w*|город|города|городу|транзит\w*|збил\w*|збит\w*|збиття|впал\w*|впав\w*|падає|вибух\w*|взрыв\w*|зник\w*|чути|чую|тиша|чисто|укрил\w*|увага|тривога|ситуац\w*|оновлен\w*|відбій|не|без|все|всі|пуск\w*|груп\w*|місто|штук\w*|висота|захід|схід|північ|південь|база|базар|україн(?!к)\w*|украин(?!к)\w*|країн\w*|стран\w*|росі\w*|росси\w*|рф|європ\w*|зала|орлан|мавік|червоним|жовтим|зеленим|синім|білим|помаранчевим"
        + @"|балалайк\w*|турб(?:а|и|у|о|ою|і)|косилк\w*|мінус\w*|кружля\w*|обидва|обидві|обоє|оба|виліт|вильот\w*|почули|актуальн\w*|локаційн\w*|втрачен\w*|перетин\w*|острів|мости)$",
        RegexOptions.IgnoreCase);
    // Прикметник-частина назви («Нові», «Велика») сам по собі — не місце.
    static readonly Regex AdjPart = new(@"^(?:нов|стар|вел|мал|верх|нижн|біл|чорн|черв|зелен|середн|північн|південн|східн|західн)\w*$", RegexOptions.IgnoreCase);

    /// Варіанти назви з фрази, по черзі. <paramref name="hint"/> — область з самої фрази
    /// («(Київська обл.)», «Зпр:», «на Одещині»), <paramref name="hromada"/> — «… ТГ».
    static List<string> PlaceVariants(string phrase, out string? hint, out bool hromada, bool split = false)
    {
        hint = null;
        var p = phrase.Replace('’', '\'').Replace('ʼ', '\'').Replace('`', '\'');
        // «2 групи ракет вилізли на Корсунь» (11.12 11:15) — Корсунь-Шевченківський на Черкащині, а не окупований
        // Корсунь на Донеччині («Донеччина: Ракета ×2 → Корсунь»).
        p = Regex.Replace(p, @"(?<!\p{L})Корсун(?:ь|я|і|ю|ем)?(?![\p{L}\-])", "Корсунь-Шевченківський");
        // «падають на Черкаську дамбу», «на Черкаський міст» (1.12 11:31) — Черкаси, а не село Черкаське на Дніпропетровщині.
        p = Regex.Replace(p, @"(?<!\p{L})Черкаськ\p{L}*\s+(?:дамб|міст|мост|ТЕЦ|аеропорт|порт|набережн)\p{L}*", "Черкаси", RegexOptions.IgnoreCase);
        // Дужки: область/район — підказка; інша назва («Траса Слов'янськ/Ізюм (Хрестище)») — точніше місце.
        var inner = new List<string>();
        foreach (Match m in Regex.Matches(p, @"\(([^)]*)\)"))
        {
            var pr = m.Groups[1].Value.Trim();
            if (OblastHint(pr) is { } h) hint = h;
            else if (RaionGeo.Find(PlaceFinder.Norm(pr), Array.Empty<string>()) is { } rg)
                hint = Geo.Canonical(OblastGeo.Region(rg.lat, rg.lon)) ?? hint;
            // Але не стара назва вулиці («вулиця Бориса Мозолевського (Фрунзе)») — то не село Фрунзе.
            else if (pr.Length > 2 && char.IsUpper(pr[0]) && !Regex.IsMatch(p, @"вулиц|проспект|площ|бульвар|провулок|\bул\.", RegexOptions.IgnoreCase))
                inner.Add(pr);
        }
        p = Regex.Replace(p, @"\([^)]*\)", " ");
        // «Зпр: …», «Франківська: …», «Чернігівщина: …»
        var mh = Regex.Match(p, @"^\W*([\p{L}'\-]{2,20}(?:\s+обл\.?)?)\s*:\s*");
        if (mh.Success && OblastHint(mh.Groups[1].Value) is { } h2) { hint = h2; p = p[mh.Length..]; }
        // Хвіст «на Одещині» — підказка; «з Тернопільщини», «в області» — просто відрізаємо.
        var tail = Regex.Match(p, @"\s+(?:(на|в|у)|з|із|зі|від|по)\s+([\p{L}'\-]+(?:щин|ччин)\w*)\b.*$|\s+(?:на|в|у)\s+(?:\S+\s+)?област\w*.*$", RegexOptions.IgnoreCase);
        if (tail.Success)
        {
            if (tail.Groups[1].Success && Geo.Canonical(tail.Groups[2].Value) is { } th) hint ??= th;
            p = p[..tail.Index];
        }
        hromada = Regex.IsMatch(p, @"\b(?:ТГ|ОТГ|громад\w*)\b", RegexOptions.IgnoreCase);

        var res = new List<string>();
        foreach (var alt in Regex.Split(p, @"\s*/\s*"))
        {
            var a = alt.Trim();
            // «Херсонський район», «Нікопольський р-н» — район цілком (RaionGeo).
            if (Regex.Match(a, @"^\W*([\p{L}'\-]+\s+(?:район\w*|р-н\w*))\W*$", RegexOptions.IgnoreCase) is { Success: true } rm)
            { res.Add(rm.Groups[1].Value); continue; }
            var toks = a.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(t => Regex.Replace(t, @"^[^\p{L}\d]+|[^\p{L}\d.]+$", ""))
                .Select(t => Regex.Replace(t, @"[-/](?:район|р-н)$", "", RegexOptions.IgnoreCase))
                .Where(t => t.Length > 0).ToList();
            int i = 0;
            while (i < toks.Count && (LeadWord.IsMatch(toks[i].TrimEnd('.')) || char.IsDigit(toks[i][0]) || NotName.IsMatch(toks[i].TrimEnd('.'))))
                i++;
            if (i >= toks.Count) continue;
            // Назва — до 3 слів з великої («Біла Церква», «Нові Санжари»); з малої — лише
            // останнє слово одразу після «курс»/«на» («Жабки курс осняг»).
            bool lowOk = i == toks.Count - 1 && toks[i].Length >= 5
                         && (toks.Count == 1 || Regex.IsMatch(toks[i - 1], "^(?:курс|курсом|на|бік|напрямку|до)$", RegexOptions.IgnoreCase));
            var run = new List<string>();
            for (int j = i; j < toks.Count && run.Count < 3; j++)
            {
                var t = toks[j];
                // «ТЕЦ 6» — номер станції частина назви.
                if (t.All(char.IsDigit) && run.Count > 0 && Regex.IsMatch(run[^1], "^(?:ТЕЦ|ТЭЦ)$", RegexOptions.IgnoreCase)) { run.Add(t); continue; }
                // «на Північний міст» (15.12 21:22, «Іскандер-М» по Києву) — міст, а не село Північне на Донеччині.
                if (run.Count > 0 && Regex.IsMatch(t, @"^(?:міст|мост|моста|мосту)$", RegexOptions.IgnoreCase)) { run.Add(t); continue; }
                if (NotName.IsMatch(t.TrimEnd('.')) || !char.IsUpper(t[0]) && !lowOk) break;
                run.Add(t);
            }
            if (run.Count == 0) continue;
            // «у напрямку Макарова» (12.12 10:58) — Макарів на Київщині, а не село Макарове на Одещині:
            // «4 крылатые РАКЕТЫ на Макаров» (рос., 10:58 @Nablydatel_Dozor) — теж він: ×4 летіли через Харківщину на Одещину.
            // родовий «-ова/-ову» — від «-ів» (Іванкова, Макарова), якщо такої назви немає дослівно.
            if (Regex.Match(run[^1], @"^(\p{Lu}\p{L}+)ов(?:а|у|ом|і|)$") is { Success: true } gm && !PlaceFinder.IsRealName(run[^1])
                && PlaceFinder.IsRealName(gm.Groups[1].Value + "ів"))
                run[^1] = gm.Groups[1].Value + "ів";
            // «в сторону Наливайковки» (рос., 12.12 11:12) — Наливайківка, а не Наливайка на Кіровоградщині.
            else if (Regex.Match(run[^1], @"^(\p{Lu}\p{L}+)овк(?:а|и|у|е|ой)$") is { Success: true } rm2 && !PlaceFinder.IsRealName(run[^1])
                     && PlaceFinder.IsRealName(rm2.Groups[1].Value + "івка"))
                run[^1] = rm2.Groups[1].Value + "івка";
            res.Add(string.Join(' ', run).TrimEnd('.'));
            // «Кушугум Балабине» → «Кушугум», «Балабине»; але не «Нові» з «Нові Будинки».
            if (run.Count > 1 && split)
                foreach (var t in run)
                    if (t.TrimEnd('.').Length >= 6 && !AdjPart.IsMatch(t)) res.Add(t.TrimEnd('.'));
            // «Червоногригор.» — скорочення.
            if (run[^1].EndsWith('.')) res.Add(run[^1]);
        }
        res.AddRange(inner); // уточнення в дужках («(Хрестище)») — коли основну назву не знайшли
        // «Червоногригорівська ТГ» → Червоногригорівка; «Марганецька» → Марганець; «Покровська» → Покровське.
        if (hromada)
            foreach (var c in res.ToList())
                if (Regex.Match(c, @"^(.*?)(ськ|цьк)(?:а|ої|ій|у)$") is { Success: true } hm)
                {
                    var stem = hm.Groups[1].Value;
                    res.AddRange(hm.Groups[2].Value == "цьк" ? new[] { stem + "ць", stem + "цьке" } : new[] { stem + "ка", stem + "ське", stem + "ськ" });
                }
        // Російською: «Изюм», «Ольшаны», «Игрень», «Березовка» → українське написання.
        foreach (var c in res.ToList())
        {
            if (RuToUk(c) is var u && u != c) res.Add(u);
            // «Хмельницкий», «Луцк», «Краматорска» — лише м'який знак (решта літер ті самі).
            if (Regex.Replace(c, @"([сц])к(ий|ого|ому|им|а|у|ом|е)?$", "$1ьк$2") is var soft && soft != c) res.Add(soft);
        }
        return res.Distinct().ToList();
    }

    // Російські назви, що не перекладаються по літерах.
    static readonly Dictionary<string, string> RuNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Киев"] = "Київ", ["Киева"] = "Київ", ["Харьков"] = "Харків", ["Харькова"] = "Харків", ["Днепр"] = "Дніпро",
        ["Одесса"] = "Одеса", ["Одессу"] = "Одеса", ["Николаев"] = "Миколаїв", ["Запорожье"] = "Запоріжжя",
        ["Чернигов"] = "Чернігів", ["Сумы"] = "Суми", ["Кривой Рог"] = "Кривий Ріг", ["Песочин"] = "Пісочин",
        ["Волчанск"] = "Вовчанськ", ["Чугуев"] = "Чугуїв", ["Купянск"] = "Куп'янськ", ["Лозовая"] = "Лозова",
        ["Днепра"] = "Дніпро", ["Сум"] = "Суми", ["Запорожья"] = "Запоріжжя", ["Николаева"] = "Миколаїв", ["Чернигова"] = "Чернігів",
        ["Полтавы"] = "Полтава", ["Одессы"] = "Одеса", ["Кривого Рога"] = "Кривий Ріг", ["Житомира"] = "Житомир", ["Херсона"] = "Херсон",
        // 11.12 @cxidua «курсом на Кировоград/Винницу», «Ещё 8 ракет курсом на Канев»: «Винница» ставала селом під Ізюмом,
        // «Канев» — не знайдено.
        ["Винница"] = "Вінниця", ["Винницу"] = "Вінниця", ["Винницы"] = "Вінниця", ["Виннице"] = "Вінниця", ["Кировоград"] = "Кропивницький", ["Кремінь"] = "Кременчук", ["Кремень"] = "Кременчук", ["Кировограда"] = "Кропивницький", ["Кировограду"] = "Кропивницький", ["Кропивницкий"] = "Кропивницький", ["Кропивницкого"] = "Кропивницький", ["Черкассы"] = "Черкаси", ["Черкасс"] = "Черкаси", ["Канев"] = "Канів", ["Канева"] = "Канів", ["Каневу"] = "Канів", ["Уманя"] = "Умань", ["Уманю"] = "Умань", ["Белая Церковь"] = "Біла Церква", ["Кременчуг"] = "Кременчук", ["Кременчуга"] = "Кременчук", ["Кременчугу"] = "Кременчук", ["Ровно"] = "Рівне", ["Ровноа"] = "Рівне", ["Ровноу"] = "Рівне", ["Хмельницкий"] = "Хмельницький", ["Хмельницкого"] = "Хмельницький", ["Тернополь"] = "Тернопіль", ["Тернополя"] = "Тернопіль", ["Тернополю"] = "Тернопіль", ["Львов"] = "Львів", ["Львова"] = "Львів", ["Львову"] = "Львів", ["Ивано-Франковск"] = "Івано-Франківськ", ["Ивано-Франковска"] = "Івано-Франківськ", ["Ивано-Франковску"] = "Івано-Франківськ", ["Луцк"] = "Луцьк", ["Луцка"] = "Луцьк", ["Луцку"] = "Луцьк", ["Ужгорода"] = "Ужгород", ["Ужгороду"] = "Ужгород", ["Черновцы"] = "Чернівці", ["Черновц"] = "Чернівці", ["Житомиру"] = "Житомир", ["Полтаву"] = "Полтава", ["Полтаве"] = "Полтава", ["Херсону"] = "Херсон", ["Смела"] = "Сміла", ["Смелу"] = "Сміла", ["Смелы"] = "Сміла", ["Смеле"] = "Сміла", ["Золотоношу"] = "Золотоноша", ["Золотоношы"] = "Золотоноша", ["Золотоноше"] = "Золотоноша", ["Первомайск"] = "Первомайськ", ["Первомайска"] = "Первомайськ", ["Первомайску"] = "Первомайськ", ["Вознесенск"] = "Вознесенськ", ["Вознесенска"] = "Вознесенськ", ["Вознесенску"] = "Вознесенськ", ["Новоукраинка"] = "Новоукраїнка", ["Новоукраинку"] = "Новоукраїнка", ["Новоукраинкы"] = "Новоукраїнка", ["Новоукраинке"] = "Новоукраїнка", ["Александрия"] = "Олександрія", ["Александрию"] = "Олександрія", ["Александрии"] = "Олександрія", ["Каменское"] = "Кам'янське", ["Каменского"] = "Кам'янське", ["Павлограда"] = "Павлоград", ["Павлограду"] = "Павлоград", ["Никополь"] = "Нікополь", ["Никополя"] = "Нікополь", ["Никополю"] = "Нікополь", ["Бровары"] = "Бровари", ["Бровар"] = "Бровари", ["Борисполь"] = "Бориспіль", ["Борисполя"] = "Бориспіль", ["Борисполю"] = "Бориспіль", ["Фастов"] = "Фастів", ["Фастова"] = "Фастів", ["Фастову"] = "Фастів", ["Обухов"] = "Обухів", ["Обухова"] = "Обухів", ["Обухову"] = "Обухів", ["Нежин"] = "Ніжин", ["Нежина"] = "Ніжин", ["Нежину"] = "Ніжин", ["Прилукиа"] = "Прилуки", ["Прилукиу"] = "Прилуки", ["Конотопа"] = "Конотоп", ["Конотопу"] = "Конотоп", ["Шостку"] = "Шостка", ["Шосткы"] = "Шостка", ["Шостке"] = "Шостка", ["Лубны"] = "Лубни", ["Лубн"] = "Лубни", ["Миргорода"] = "Миргород", ["Миргороду"] = "Миргород", ["Еланец"] = "Єланець", ["Марганец"] = "Марганець", ["Трускавец"] = "Трускавець", ["Кролевец"] = "Кролевець", ["Кременец"] = "Кременець", ["Тростянец"] = "Тростянець", ["Бобринец"] = "Бобринець", ["Козелец"] = "Козелець", ["Корец"] = "Корець", ["Воловец"] = "Воловець", ["Еланеца"] = "Єланець", ["Еланецу"] = "Єланець", ["Баштанку"] = "Баштанка", ["Баштанкы"] = "Баштанка", ["Баштанке"] = "Баштанка", ["Новый Буг"] = "Новий Буг", ["Южноукраинск"] = "Южноукраїнськ", ["Южноукраинска"] = "Южноукраїнськ", ["Южноукраинску"] = "Южноукраїнськ", ["Ладыжин"] = "Ладижин", ["Ладыжина"] = "Ладижин", ["Ладыжину"] = "Ладижин", ["Гайсина"] = "Гайсин", ["Гайсину"] = "Гайсин", ["Казатин"] = "Козятин", ["Казатина"] = "Козятин", ["Казатину"] = "Козятин", ["Белую Церковь"] = "Біла Церква", ["Белой Церкви"] = "Біла Церква",
    };

    static string? TailOblast(string clean)
    {
        var lines = clean.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count < 2) return null;
        var obl = lines.Skip(1).Where(l => Regex.IsMatch(l, @"(?:обл|област)", RegexOptions.IgnoreCase) && l.Length <= 40)
                       .Select(l => Geo.Canonical(l)).Where(o => o is not null).Distinct().ToList();
        return obl.Count == 1 && Geo.Canonical(lines[0]) is null ? obl[0] : null;
    }

    static string RuToUk(string s)
    {
        if (RuNames.TryGetValue(s, out var known)) return known;
        if (!Regex.IsMatch(s, @"[ыэёъЫЭ]|^[Ии]|ск(?:ое)?$|цк(?:а|у|ом|е)?$|ая$|ое$|[ое]вка$")) return s; // схоже на українське — не чіпаємо
        // Спершу «и»→«і», потім «ы»→«и» (інакше «Ольшаны» ставали б «Ольшані»).
        var t = s.Replace('и', 'і').Replace('И', 'І')
                 .Replace('ы', 'и').Replace('Ы', 'И').Replace('э', 'е').Replace('Э', 'Е').Replace('ё', 'е').Replace('ъ', '\'');
        t = Regex.Replace(t, @"с?ское$", "ське"); t = Regex.Replace(t, @"с?ск$", "ськ"); // «Черкасское» → «Черкаське»
        t = Regex.Replace(t, @"цк(а|у|ом|е)?$", "цьк$1"); // «Луцка» → «Луцька»
        t = Regex.Replace(t, @"ая$", "а"); t = Regex.Replace(t, @"ое$", "е");
        t = Regex.Replace(t, @"[ое]вка$", "івка"); t = Regex.Replace(t, @"ій$", "ий");
        return t;
    }

    // «Місто» в пості регіонального каналу — його обласний центр (Донеччина — Краматорськ).
    // «на місто / на город» у каналі одного міста — саме це місто, а не останнє село, про яке писав канал.
    static readonly Dictionary<string, string> HomeCity = new(StringComparer.OrdinalIgnoreCase)
    {
        ["monitor1654"] = "Харків", ["tlknewsua"] = "Харків", ["cxidua"] = "Харків", ["kharkivlife"] = "Харків", ["Karkivw"] = "Харків",
        ["kharkov_media"] = "Харків", ["place_kharkiv"] = "Харків", ["NochnojDozorKh"] = "Харків", ["Nablydatel_Dozor"] = "Харків",
        ["nikalert"] = "Нікополь", ["kremen_sv"] = "Кременчук", ["korostentoday"] = "Коростень", ["kramatorsk_radar"] = "Краматорськ",
    };

    static readonly Dictionary<string, string> Capitals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Харківська"] = "Харків", ["Київська"] = "Київ", ["Сумська"] = "Суми", ["Дніпропетровська"] = "Дніпро",
        ["Запорізька"] = "Запоріжжя", ["Полтавська"] = "Полтава", ["Чернігівська"] = "Чернігів", ["Одеська"] = "Одеса",
        ["Миколаївська"] = "Миколаїв", ["Херсонська"] = "Херсон", ["Донецька"] = "Краматорськ", ["Черкаська"] = "Черкаси",
        ["Кіровоградська"] = "Кропивницький", ["Вінницька"] = "Вінниця", ["Житомирська"] = "Житомир",
        ["Хмельницька"] = "Хмельницький", ["Рівненська"] = "Рівне", ["Львівська"] = "Львів", ["Волинська"] = "Луцьк",
        ["Тернопільська"] = "Тернопіль", ["Івано-Франківська"] = "Івано-Франківськ", ["Закарпатська"] = "Ужгород",
        ["Чернівецька"] = "Чернівці",
    };

    static readonly HashSet<string> BigCities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Кривий Ріг", "Кременчук", "Кам'янське", "Біла Церква", "Нікополь", "Павлоград", "Мелітополь", "Бердянськ", "Маріуполь",
        "Умань", "Бровари", "Бориспіль", "Конотоп", "Шостка", "Ніжин", "Лубни", "Мукачево", "Дрогобич", "Бердичів", "Ізмаїл",
        "Олександрія", "Слов'янськ", "Краматорськ", "Покровськ", "Енергодар", "Чорноморськ", "Кам'янець-Подільський", "Коростень",
        "Славутич", "Фастів", "Охтирка", "Ромни", "Прилуки", "Миргород", "Лозова", "Ізюм", "Чугуїв", "Куп'янськ", "Вишгород",
        "Ірпінь", "Обухів", "Васильків", "Звягель", "Южноукраїнськ", "Вознесенськ", "Первомайськ", "Сарни", "Ковель",
        // Цілі крилатих ракет (ГЕС, ТЕС, мости): харківський агрегатор «Ещё 8 ракет курсом на Канев» (11.12) не знаходив.
        "Канів", "Сміла", "Золотоноша", "Ладижин", "Бурштин", "Нетішин", "Вараш", "Трипілля", "Новодністровськ",
    };

    /// Обласний центр або велике місто за назвою (будь-який відмінок), без сіл-тезок.
    static (string name, double lat, double lon)? BigCity(string name) =>
        // «Рівненщина», «Київщина», «Сумська» — область, а не її центр.
        !Regex.IsMatch(name, @"(?:щин|ччин|чин)\p{L}*$|обл", RegexOptions.IgnoreCase)
        && ThreatGeo.Resolve(RuToUk(name)) is { } cg
        && (Geo.Canonical(name) is null || PlaceFinder.Literal(cg.name, RuToUk(name))) && (Capitals.Values.Contains(cg.name) || BigCities.Contains(cg.name))
        && PlaceFinder.Literal(cg.name, RuToUk(name)) ? cg : null;

    /// Велике місто в заголовку поста: «Чернігів: …», «Суми - вибухи…», «Харьков. ⏎ …», «Київ: ⏎ …», «Дніпро, обидва…».
    /// Лише в короткому пості про засіб у повітрі (не оголошення, не реклама «НІКОПОЛЬ, У НАС…»).
    static (string name, double lat, double lon)? HeadCity(string text) =>
        text.Length > 220 || text.Length > 100 && !(DroneWord.IsMatch(text) || RocketWord.IsMatch(text) || WeaponCatalog.Match(text) is not null)
        || AlarmOnly.IsMatch(text) || AlertNotice.IsMatch(text) ? null :
        Regex.Match(text, @"^[^\p{L}\n]*(\p{Lu}[\p{L}'’ʼ\-]{2,}(?:\s+\p{Lu}[\p{L}'’ʼ\-]{2,})?)\s*(?:[,:!—–]|\s-\s|\.?[ \t]*\n|\s+(?:червон|жовт|вибух|гучно|тривог)\p{L}*)") is { Success: true } m
            ? BigCity(m.Groups[1].Value) : null;

    /// Знайти місце з фрази поста. <paramref name="hadName"/> = false — у фразі взагалі
    /// немає назви («Збили», «Транзит»), тобто це не «не знайдено», а «без місця».
    DateTime _postAt;
    /// Село з запасного довідника (GeoNames): одне поруч із попередньою міткою каналу (≤ 30 хв тому) чи одне в регіоні.
    (string name, double lat, double lon)? VillageFallback(IEnumerable<string> vars, IReadOnlyCollection<string> region, SourceInfo src)
    {
        (double lat, double lon)? anchor = _lastPlaced.TryGetValue(src.User, out var lp) && _postAt - lp.at <= TimeSpan.FromMinutes(30)
            ? lp.pos : null;
        foreach (var v in vars)
        {
            // «повз Миколаївську область» (11.12 10:47 @taktychna_rukavuchkaa) — область, а не село Миколаївське на Чернігівщині;
            // «на Кировоград/Винницу» — обласний центр, а не село Винниця під Ізюмом.
            if (Regex.IsMatch(v, @"(?:ськ|цьк|зьк|ск|цк)(?:а|у|ої|ій|ий|ого|е|ая|ую|ой)$", RegexOptions.IgnoreCase) && Geo.Canonical(v) is not null) continue;
            if (BigCity(v) is not null) continue;
            if (!v.EndsWith('.') && Villages.Find(v, anchor, region) is { } vg && !PlaceFinder.Crimea(vg.lat, vg.lon))
                return vg;
        }
        return null;
    }

    (string name, double lat, double lon)? Locate(string phrase, string? oblast, SourceInfo src, bool bare, out bool hadName)
    {
        var g = LocateCore(phrase, oblast, src, bare, out hadName);
        if (g is { name: "Оболонь", lat: > 50 } or { name: "Дніпро (Київ)" }) return g; // район Києва — запасний довідник не підміняє його чернігівським Оболонням
        // «Бере курс до Михайлівки» (18.12 08:54 @eyes_everywhere_ua) за хвилину після «Вільнянськ» — Михайлівка за 13 км
        // від Вільнянська, а не тезка з Cities.cs за 75 км (шахед «стрибав» на південь області, далі губився слід).
        // Лише село, не обласний центр / велике місто, і лише коли канал щойно (≤ 5 хв) ставив мітку поруч.
        if (g is { } r && !Capitals.Values.Contains(r.name) && !BigCities.Contains(r.name)
            && _lastPlaced.TryGetValue(src.User, out var lp) && _postAt - lp.at <= TimeSpan.FromMinutes(5)
            && ThreatGeo.Km(lp.pos, (r.lat, r.lon)) > 40
            && Regex.Replace(phrase, @"^\W*(?:(?:на|до|повз|через|в|у|над|біля|курс(?:ом)?)\s+)+", "", RegexOptions.IgnoreCase).Trim() is { Length: > 0 } nm
            && Villages.Near(nm, lp.pos, 20) is { } vn)
            return vn;
        // «Бандероль на Дмитрівку», «повз Рубанівське» від @shovnebi (Дніпропетровщина/Запоріжжя, 16.12 15:54): у Cities.cs
        // таких сіл у цих областях нема — брало тезку на Полтавщині чи Рубанівку на Херсонщині. Якщо в області каналу
        // є рівно одне таке село (запасний довідник) — воно.
        if (g is { } r2 && !r2.name.EndsWith("(обл.)", StringComparison.Ordinal) && !Capitals.Values.Contains(r2.name) && !BigCities.Contains(r2.name)
            && (oblast is { } o1 ? new[] { o1 } : src.Oblasts) is { Length: > 0 and <= 3 } reg
            && !reg.Any(o => PlaceFinder.InOblast((r2.lat, r2.lon), o, 15))
            && Regex.Replace(phrase, @"^\W*(?:(?:на|до|повз|через|в|у|над|біля|курс(?:ом)?)\s+)+", "", RegexOptions.IgnoreCase).Trim() is { Length: > 0 } nm2
            && _lastPlaced.TryGetValue(src.User, out var lp2) && _postAt - lp2.at <= TimeSpan.FromMinutes(30)
            && Villages.Near(nm2, lp2.pos, 80) is { } vnear && ThreatGeo.Km(lp2.pos, (vnear.lat, vnear.lon)) < ThreatGeo.Km(lp2.pos, (r2.lat, r2.lon)) / 2)
            // «Кр.Ріг: Х-59 біля Кочубеівки» (17.12 13:51 @nikalert): Кочубеївка під Кривим Рогом, а не полтавська за 250 км.
            return vnear;
        if (g is { } r3 && !r3.name.EndsWith("(обл.)", StringComparison.Ordinal) && !Capitals.Values.Contains(r3.name) && !BigCities.Contains(r3.name)
            && (oblast is { } o3 ? new[] { o3 } : src.Oblasts) is { Length: > 0 and <= 3 } reg3
            && !reg3.Any(o => PlaceFinder.InOblast((r3.lat, r3.lon), o, 15))
            && Regex.Replace(phrase, @"^\W*(?:(?:на|до|повз|через|в|у|над|біля|курс(?:ом)?)\s+)+", "", RegexOptions.IgnoreCase).Trim() is { Length: > 0 } nm3
            && Villages.CountIn(nm3, reg3) is var nIn && nIn > 0)
        {
            if (nIn == 1 && Villages.Find(nm3, null, reg3) is { } vr) return vr;
            // Кілька таких сіл у самій області каналу (Дмитрівок на Дніпропетровщині — 8): не знаємо, котре, але точно
            // не тезка з сусідньої області — «місце не знайдено», ніж хибна тривога на Полтавщині.
            return null;
        }
        return g;
    }

    /// «Київщину, Вишгородський район» (@mon1tor_ua — кожен пост так), «Рожни, Київщина», «Харківщину/Сумщину», «Франківщині курсом
    /// на Обертин», «Чернігівську ТЕЦ», «Волинь» → місце й область. whole: місця в довіднику нема — тоді хоч область.
    static (string? phrase, string? oblast, bool whole) Unwrap(string phrase)
    {
        var p = phrase.Trim().TrimEnd('.', '!', ' ', ';', '‼', '❗', '\uFE0F');
        p = Regex.Replace(p, @"\s+(?:[ХXхx]-?\d{2,3}|заход(?:ять|ит|ить)|залітають|залітає|уважно|(?:[-–—]\s*)?увага)$", "", RegexOptions.IgnoreCase).TrimEnd();
        // «⚠️ Гатне Герань-5» (22.12 21:33 @shahedradar) — тип після назви місця.
        p = Regex.Replace(p, @"\s+(?:герань|герані|geran)[\s-]?\d?$", "", RegexOptions.IgnoreCase).TrimEnd();
        p = Regex.Replace(p, @"^\W*\d+\s*[хx]?\s*(?:КР|ракет\p{L}*|калібр\p{L}*)\s+(?:на|до|у бік|в бік)\s+", "", RegexOptions.IgnoreCase);
        p = Regex.Replace(p, @"(?<!\p{L})ЧЗВ\s*[-–—/]\s*(?=\p{Lu})", "");
        p = Regex.Replace(p, @"(?<!\p{L})(Київськ\p{L}*)\s+(?:ВДСХ|вдсх|в-ще)(?!\p{L})", "Київське водосховище");
        static string? Obl(string x) => Regex.IsMatch(x.Trim(), @"^запоріжж", RegexOptions.IgnoreCase) ? null
            : Geo.Canonical(Regex.Replace(Regex.Replace(Regex.Replace(x.Trim(), @"^(?:(?:на|в|у|над|повз|через)\s+)", "", RegexOptions.IgnoreCase),
                @"^(волин)(?:і|ню)$", "$1ь", RegexOptions.IgnoreCase), @"^(буковин)(?:у|і|ою)$|^((?:за|при)карпатт)(?:і|ю|ям)$", m => m.Groups[1].Success ? m.Groups[1].Value + "а" : m.Groups[2].Value + "я", RegexOptions.IgnoreCase));
        const string Ob = @"(?:(?:на|в|у|над|повз|через)\s+)?[\p{L}'\-]+(?:щин|ччин|чин)\p{L}{1,2}|(?:на\s+)?(?:Волин[ьі]|Буковин[аіу]|(?:За|При)карпатт[яіюу])";
        // Регістр має значення: назви — з великої.
        if (Regex.Match(p, $@"^\W*({Ob})$") is { Success: true } a && !Regex.IsMatch(p, @"щин|ччин|чин") && Obl(a.Groups[1].Value) is { } ao) return (null, ao, false);
        if (Regex.Match(p, $@"^\W*({Ob})\s*/\s*({Ob})$") is { Success: true } b && Obl(b.Groups[1].Value) is { } bo) return (null, bo, false);
        if (Regex.Match(p, $@"^\W*({Ob})\s*,\s*(\p{{Lu}}[^,;\n]*)$") is { Success: true } c && Obl(c.Groups[1].Value) is { } co && Obl(c.Groups[2].Value) is null) return (c.Groups[2].Value, co, true);
        if (Regex.Match(p, $@"^\W*({Ob})\s+(?:(?:йдуть|йде|летять|летить|прямують|прямує|рухаються)\s+)?(?:курс\p{{L}}*\s+)?(?:на|до|у бік|в бік)\s+(\p{{Lu}}[^,;\n]*)$") is { Success: true } d
            && Obl(d.Groups[1].Value) is { } d1 && Obl(d.Groups[2].Value) is null) return (d.Groups[2].Value, d1, false);
        if (Regex.Match(p, $@"^\W*(\p{{Lu}}[^,;/\n]*?)\s*,\s*({Ob})$") is { Success: true } e && Obl(e.Groups[2].Value) is { } eo && Obl(e.Groups[1].Value) is null) return (e.Groups[1].Value, eo, false);
        if (Regex.Match(p, @"^\W*(\p{Lu}\p{L}+ськ)(?:у|а|ій|ою)\s+ТЕЦ$") is { Success: true } t && Capitals.TryGetValue(t.Groups[1].Value + "а", out var tc) && tc is not ("Одеса" or "Київ" or "Харків"))
            return (tc, null, false);
        if (Regex.Match(p, @"^\W*ТЕЦ\s*,?\s+(\p{Lu}\p{L}{3,})$") is { Success: true } t2) return (t2.Groups[1].Value, null, false);
        return (p.Length > 0 && p != phrase.Trim() ? p : null, null, false);
    }

    // Пост називає крилаті / калібри / Х-101: ракета летить за тисячу кілометрів від регіону каналу («Франківщина: 2х КР на
    // Рогатин» від харківського) — назва без тезок знаходиться по всій країні.
    bool _postCruise;

    (string name, double lat, double lon)? LocateCore(string phrase, string? oblast, SourceInfo src, bool bare, out bool hadName)
    {
        hadName = true;
        // Хвиля крилатих 20.11: пів країни в одному пості — область названо поряд із місцем.
        if (Unwrap(phrase) is var (up, uo, whole))
        {
            if (uo is not null && up is not null && whole)
            {
                if (LocateCore(up, uo, src, false, out _) is { } inner) return inner;
                if (OblastGeo.PartPoint(uo, null) is { } wp) return (OblastGeo.Region(wp.lat, wp.lon) + " (обл.)", wp.lat, wp.lon);
            }
            else if (uo is not null && up is null && OblastGeo.PartPoint(uo, null) is { } op0) return (OblastGeo.Region(op0.lat, op0.lon) + " (обл.)", op0.lat, op0.lon);
            else if (up is not null) { phrase = up; oblast = uo ?? oblast; }
        }
        // «Крилаті ракети в бік Рівне» (20.11 06:07 @krop_vanek) — кіровоградське село Рівне, а не обласний центр за 400 км.
        if (src.Oblasts.Length == 1 && src.Oblasts[0] == "Кіровоградська" && oblast is null or "Кіровоградська" && Regex.IsMatch(phrase, @"^\W*(?:на\s+)?Рівне\W*$")
            && src.Oblasts.FirstOrDefault() == "Кіровоградська" && PlaceFinder.FindIn("Рівне", "Кіровоградська") is { } krv) return krv;
        // «4 цілі на столицю» — Київ, звідки б не писав канал (25.11: запорізький канал → село Стила на Донеччині).
        if (Regex.IsMatch(phrase, @"^\W*(?:на\s+|над\s+|по\s+)?столиц\p{L}*(?:\W*$|\s*:)", RegexOptions.IgnoreCase)) return ("Київ", 50.4547, 30.5238);
        // «на схід Кіровоградщини з Дніпропетровщини», «північ Чернігівщини» — частина області.
        var pm = Regex.Match(phrase, @"^\W*(?:на\s+)?(півн\w*|півд\w*|сх[іо]д\w*|зах[іо]д\w*|центр\w*)(?:[\s-]+(сх\w*|зах\w*))?\s+([\p{L}'\-]+(?:щин|ччин)\w*)", RegexOptions.IgnoreCase);
        if (pm.Success && Geo.Canonical(pm.Groups[3].Value) is { } po
            && OblastGeo.PartPoint(po, pm.Groups[1].Value + " " + pm.Groups[2].Value) is { } pp)
            return (OblastGeo.Region(pp.lat, pp.lon) + " (обл.)", pp.lat, pp.lon);

        // «Ціль на місто», «Цель на город» — місто КАНАЛУ (обласний центр), а не село Городне.
        // «Над містом перехоплювачі» — це не ціль: «містом» лише в кінці фрази або перед комою.
        if (Regex.IsMatch(phrase, @"^\W*(?:на\s+|в\s+|над\s+)?(?:(?:город|городу|міст[оау]|місті)(?!\p{L})(?!\s*(?-i:\p{Lu}))|(?:городом|містом)\s*(?:$|[,.!]|вже\b|досі\b|ще\b))", RegexOptions.IgnoreCase))
            return src.Oblasts.Length > 0 && Capitals.TryGetValue(src.Oblasts[0], out var cap) ? ThreatGeo.Resolve(cap) : null;

        // «Реактив на Київщину», «Мопед на Дніпропетровщині», «Циркони на Вінничину» (з одним «ч»),
        // «Чернігівська область», «на Полтавскую область» — лише область: приблизна точка в ній.
        if (Regex.Match(phrase, @"^\W*(?:(?:на|в|у|по|над|повз|через)\s+)?([\p{L}'\-]+(?:щин|чин)\w*|[\p{L}'\-]+\s+(?:обл|област[ьіи]|области))(?:\W*$|\s+(?:в|у|на|до|курс\p{L}*|напрям\p{L}*)\s.*$)", RegexOptions.IgnoreCase) is { Success: true } om
            && Geo.Canonical(om.Groups[1].Value) is { } oc && OblastGeo.PartPoint(oc, null) is { } op)
            return (OblastGeo.Region(op.lat, op.lon) + " (обл.)", op.lat, op.lon);

        // «на Корюківку р-н», «Павлоград/р-н» — «в районі Корюківки», тобто саме місто, а не центр району.
        // «Корюківський р-н», «Харківський район» (прикметник) — справжній район, лишаємо.
        if (Regex.Match(phrase, @"^(.*?\p{L}+)\s*[/ ]\s*(?:р-н|р-ну|р-ні|район\p{L}*)\W*$", RegexOptions.IgnoreCase) is { Success: true } rnm
            && !Regex.IsMatch(rnm.Groups[1].Value, @"(?:ськ|цьк|зьк|ск|цк|зк)\p{L}*$", RegexOptions.IgnoreCase))
            phrase = rnm.Groups[1].Value;
        var vars = PlaceVariants(phrase, out var hint, out bool hromada, split: bare);
        if (vars.Count == 0) { hadName = false; return null; }
        // «ДНІПРО» київського каналу (26.12 02:14 @kyiv_airdef, посеред балістики на Київ) — річка, а не місто: «Ракета» 10 хв стояла над Дніпром.
        // Лише коли ракети щойно (≤ 3 хв) були над Києвом, а над містом Дніпро — нічого: «Дніпро - тривога, летить розвід-дрон» — таки місто.
        if (bare && src.Oblasts is ["Київська"] && Regex.IsMatch(phrase.Trim(), @"^Дн[іе]пр(?:о|а|у|ом)?\W*$", RegexOptions.IgnoreCase)
            && _clusters.Values.Any(x => x.Ev?.Kind is ThreatKind.Missile or ThreatKind.Ballistic && _postAt - x.Last <= TimeSpan.FromMinutes(3) && ThreatGeo.Km(x.Pos, (50.45, 30.52)) <= 40)
            && !_clusters.Values.Any(x => _postAt - x.Last <= TimeSpan.FromMinutes(5) && ThreatGeo.Km(x.Pos, (48.465, 35.046)) <= 40))
            return ("Дніпро (Київ)", 50.447, 30.566);
        // Оболонь від чернігівського каналу посеред залпу по Києву (22.12 23:03) — район Києва, а не Оболоння на Чернігівщині; полтавська — своя.
        // «Перші над Києвом» сумського каналу (23.12 10:52) — столиця: чергування і/є в назві пошук не ловив, а свій край каналу її відкидав.
        if (Regex.IsMatch(phrase.Trim(), @"^(?:Києв(?:ом|а|у|і)|Київ|Киев(?:ом|а|у|е)?)$", RegexOptions.IgnoreCase) && ThreatGeo.Resolve("Київ") is { } kyivCity) return kyivCity;
        if (Regex.IsMatch(phrase.Trim(), @"^Оболонь\W*$", RegexOptions.IgnoreCase) && (oblast ?? "") != "Полтавська" && !src.Oblasts.Contains("Полтавська")) return ("Оболонь", 50.5132, 30.5055);
        IReadOnlyCollection<string> region = hint is { } h ? new[] { h } : oblast is { } o ? new[] { o } : src.Oblasts;
        double maxKm = bare ? 160 : 260;
        // Місцевий канал однієї-двох областей пише про свою округу: село-тезка в іншій області — не те місце
        // (28.11 13:06 @kropPPY «Бурти на Шевченку» → село Шевченка під Києвом → бот: тривога на Деміївці).
        // Великі міста й назви без тезок далі знаходяться нижче (Capitals / BigCities / Unique).
        bool local = src.Tier == SourceTier.Regional && src.Oblasts.Length is > 0 and <= 2 && hint is null
                     && (oblast is null || src.Oblasts.Contains(oblast, StringComparer.OrdinalIgnoreCase));
        bool Ours((string name, double lat, double lon) g) =>
            !local || src.Oblasts.Any(o => PlaceFinder.InOblast((g.lat, g.lon), o, 45));
        // Область названо в самому пості («Житомирщина: →Вишневе/Пулини»): місце шукаємо в ній. Спершу всі
        // варіанти там; далі — обласний центр чи назва без тезок (сусідня область), але не однойменне
        // село в іншій області.
        var named = hint ?? (oblast is { } o2 && !src.Oblasts.Contains(o2, StringComparer.OrdinalIgnoreCase) ? o2 : null);
        // Велике місто назване прямо («у бік Кременчука/Кіровоградщини») — воно, а не село-тезка з іншого кінця
        // країни (1.12 10:59: «Кременчука» → Кременчуки на Хмельниччині, мітка ракет за 443 км).
        // Саме за назвою міста, а не через Resolve: той вчиться на ходу й міг уже «запам'ятати» «Кременчука» як село.
        // Але область названо в пості, і в ній є однойменне село, а місто — в іншій області: «Кіровоградщина: Ракета
        // курсом на Рівне», «на півдні Кіровоградщини, повз Рівне, Добровеличківку» (11.12) — село Рівне, а не Рівне-місто.
        foreach (var v in vars)
            // «Первомайский» (харківське смт Первомайський) — не місто Первомайськ на Миколаївщині (18.12 09:03 @cxidua).
            if (!v.EndsWith('.') && Capitals.Values.Concat(BigCities).FirstOrDefault(c => PlaceFinder.Literal(c, v)
                    && !(Regex.IsMatch(c, @"(?:ськ|цьк|зьк)$") && Regex.IsMatch(v, @"(?:ськ|цьк|зьк|ск|цк)(?:ий|ій|ого|ому|им|ая|а|е|ое)$", RegexOptions.IgnoreCase))) is { } bcn
                && ThreatGeo.Resolve(bcn) is { } bc && bc.name == bcn
                && !(named is not null && !PlaceFinder.InOblast((bc.lat, bc.lon), named, 30) && PlaceFinder.FindIn(v, named) is not null))
                return bc;
        if (named is not null)
        {
            foreach (var v in vars)
            {
                if (v.EndsWith('.')) continue;
                if (PlaceFinder.FindIn(v, named) is { } inObl) return inObl;
                if (named == "Харківська" && KharkivMonitor.PlaceName(v) is { } khn && PlaceFinder.FindIn(khn, named) is { } khg) return khg;
            }
            foreach (var v in vars)
            {
                if (v.EndsWith('.')) continue;
                // «Дніпропетровщина: на Запоріжжя» — обласний центр сусідньої області.
                if (ThreatGeo.Resolve(v) is { } cg && Capitals.Values.Contains(cg.name) && PlaceFinder.Literal(cg.name, v)) return cg;
                // Але не «Гірницький» на Донеччині з «на Дніпропетровщині, повз Гірницьке на Кривий Ріг» (11.12 10:32):
                // названа область — назва без тезок має бути в ній чи біля межі.
                if (PlaceFinder.Unique(v) is { } u0 && PlaceFinder.InOblast((u0.lat, u0.lon), named, 60)) return u0;
            }
            // Село прямо за межею (контури спрощені), але не тезка за 50 км.
            foreach (var v in vars)
                if (!v.EndsWith('.') && PlaceFinder.FindIn(v, named, 30) is { } nearObl) return nearObl;
            // Село із запасного довідника — лише в названій області.
            if (VillageFallback(vars, new[] { named }, src) is { } nv && PlaceFinder.InOblast((nv.lat, nv.lon), named, 30)) return nv;
            // Села нема в довіднику — не вигадуємо: центр Київщини — це майже Київ, хибна тривога.
            return null;
        }
        bool kharkiv = region.Contains("Харківська", StringComparer.OrdinalIgnoreCase);
        // «Київський район‼️», «🟥🟥Київський район» у харківського каналу — район Харкова, а не Київський район
        // Полтави (16.12 08:36: ракета ×2 «летіла» з Полтавщини на Харків ще 15 хв після влучань).
        if (kharkiv && region.Count == 1 && Regex.Match(phrase, @"^\W*(?:в\s+|у\s+|на\s+|по\s+)?(київськ|кие?вск|шевченківськ|шевченковск|салтівськ|салтовск|слобідськ|слободск|немишлянськ|немышлянск|індустріальн|индустриальн|новобаварськ|новобаварск|основ'?янськ|основянск|холодногірськ|холодногорск)\p{L}*\s+(?:район|р-н)", RegexOptions.IgnoreCase) is { Success: true } khd)
        {
            var d = khd.Groups[1].Value.ToLowerInvariant();
            string dn = d.StartsWith("ки") ? "Київський" : d.StartsWith("шев") ? "Шевченківський" : d.StartsWith("салт") ? "Салтівський"
                : d.StartsWith("слоб") ? "Слобідський" : d.StartsWith("нем") ? "Немишлянський" : d.StartsWith("інд") || d.StartsWith("инд") ? "Індустріальний"
                : d.StartsWith("нов") ? "Новобаварський" : d.StartsWith("осн") ? "Основ'янський" : "Холодногірський";
            if (ThreatGeo.Resolve(dn) is { } dg) return dg;
        }
        if (kharkiv && KharkivMonitor.PlaceName(phrase, multiWord: true) is { } km && PlaceFinder.Find(km, region, maxKm) is { } kmg) return kmg;
        foreach (var v in vars)
        {
            // «Червоногригор.» — н.п. регіону, що з цього починається.
            if (v.EndsWith('.'))
            {
                if (PlaceFinder.Prefix(v.TrimEnd('.'), region, maxKm) is { } pf) return pf;
                continue;
            }
            if (PlaceFinder.Find(v, region, maxKm) is { } g && Ours(g)) return g;
            // Масиви Харкова й російські назви з місцевих каналів («Новые Дома», «Алексеевку»).
            if (kharkiv && KharkivMonitor.PlaceName(v) is { } kn && PlaceFinder.Find(kn, region, maxKm) is { } kg && Ours(kg)) return kg;
        }
        // Громада без повної назви («Червоногригор ТГ») — н.п., що з неї починається.
        if (hromada && PlaceFinder.Prefix(vars[0], region, maxKm) is { } hp) return hp;
        // Агрегатор чи місце в «чужому» регіоні: назва без тезок по всій країні («курсом на Єзупіль»).
        // Але не за пів країни від регіону каналу: «бандероль балясне курс надія» від полтавського каналу (2.12 11:05)
        // ставало Надією на Одещині (за 400 км) — села Надія з Полтавщини нема в довіднику.
        if (!bare)
            foreach (var v in vars)
                if (!v.EndsWith('.') && PlaceFinder.Unique(v) is { } u
                    && (region.Count == 0 || _postCruise || PlaceFinder.RegionKm((u.lat, u.lon), region) is not { } uk || uk <= Math.Max(maxKm, 250)))
                    return u;
        // «🚀Перемишляни», «Гончарівське» (20.11 06:49–06:53) — голе місце, а поруч щойно бачили крилаті.
        if (_cruisePts.Count > 0)
            foreach (var v in vars)
                if (!v.EndsWith('.') && PlaceFinder.Unique(v) is { } cu && !cu.name.Contains((char)40) && PlaceFinder.IsRealName(cu.name) && CruiseNear((cu.lat, cu.lon), _postAt)) return cu;
        // Голе «Дніпро!» / «2 Дніпро» з каналу іншої області (масована ракетна атака) — обласний
        // центр знають усі, тезок-сіл тут не боїмося. Так само великі міста («Кременчук!» від південного каналу).
        foreach (var v in vars)
            if (ThreatGeo.Resolve(v) is { } cg && (Capitals.Values.Contains(cg.name) || BigCities.Contains(cg.name)) && PlaceFinder.Literal(cg.name, v)) return cg;
        // «Завертає до Любимівки», «Відвернув на Скелювате» (18.12 08:51 @eyes_everywhere_ua, під Вільнянськом) — села,
        // яких нема в Cities.cs: шукаємо в запасному довіднику поруч із попередньою міткою каналу.
        if (VillageFallback(vars, region, src) is { } vf) return vf;
        return null;
    }

    // «Голі» назви від місцевих: «Оболонь», «1 Оболонь, 1 Боярка», «Коцюбинське, Ірпінь»,
    // «2 в районі Ірпеня», «Другий Білогородка», «Знову Оболонь», «Далі Федорівка», «Зпр: 1 Водяне».
    List<ThreatEvent> BareNames(string clean, SourceInfo src, DateTime at)
    {
        var res = new List<ThreatEvent>();
        // Довгий текст — це не «голий» список місць. Крім списків-«маркерів» (@nikalert:
        // «◼️ 12:16 с. Мар'ївка ⏎ ◻️ 12:16 Марганецька ТГ»).
        bool bullets = Regex.IsMatch(clean, "[◼◻▪•▫■□]");
        if (clean.Length > (bullets ? 400 : 120)) return res;
        var kind = ThreatKind.Target; string? extra = null;
        // Тип, названий У САМОМУ пості («Бандероль — Оболонь», «2 бандеролі: Дарниця»), важливіший
        // за тип попереднього поста каналу: раніше бандероль після «реактивні» ставала реактивним дроном.
        if (WeaponCatalog.Match(clean) is { } own) { kind = own.Kind; extra = WeaponCatalog.DisplayName(own); }
        else if (CtxKind(src.User, clean, at) is { } cx) { kind = cx.kind; extra = cx.extra; }
        string? obl = src.Oblasts.Length == 1 ? src.Oblasts[0] : null;
        foreach (var seg0 in Regex.Split(clean, @"[,;\n]+"))
        {
            var seg = Regex.Replace(seg0.Trim(), @"\s*/\s*", "/");
            // «◼️ 12:16 с. Мар'ївка», «◻️ Марганецька ТГ», «🟡 Херсонський район — повітряна тривога»
            seg = Regex.Replace(seg, @"^[^\p{L}\d]+", "");                            // маркери / емодзі
            seg = Regex.Replace(seg, @"^\d{1,2}[:.]\d{2}\s*", "");                   // час
            // «Зпр: 1 Новосергіївка», «Франківська: Галич/Більшівці» — область для цього й наступних рядків.
            var hm = Regex.Match(seg, @"^([\p{L}'\-]{2,20})\s*:\s*");
            if (hm.Success && OblastHint(hm.Groups[1].Value) is { } ho) { obl = ho; seg = Regex.Replace(seg[hm.Length..], @"^[^\p{L}\d]+", ""); }
            // «Херсонський район — повітряна тривога» → до тире; але «Бандероль — Оболонь» — місце ПІСЛЯ тире.
            if (!Regex.IsMatch(seg, @"^(?:бандерол|ракет|крилат|ціл[ьі]|каб|шахед|реактив|рбпла|бпла)", RegexOptions.IgnoreCase))
                seg = Regex.Split(seg, @"\s+[—–-]\s+")[0].Trim();
            seg = Regex.Replace(seg, @"^(?:с\.|с-ще|смт\.?|сел\.|м\.|село|селище|місто)\s*", "", RegexOptions.IgnoreCase);
            bool hromada = Regex.IsMatch(seg, @"\s+(?:тг|отг|громада|територіальна громада)\.?$", RegexOptions.IgnoreCase);
            seg = Regex.Replace(seg, @"\s+(?:тг|отг|громада|територіальна громада)\.?$", "", RegexOptions.IgnoreCase);
            seg = Regex.Replace(seg, @"^\d{3,5}(?:\s*-\s*\d{3,5})?\s*м\b\s*", "");    // висота «2500-2700м Спасское»
            int count = 1;
            // «16 Фонтана» — зупинка в Одесі (16-та станція Великого Фонтану), а не 16 цілей.
            var m = Regex.Match(seg, @"^(\d+)(?!\s*(?:-?(?:а|та|ти)\s+)?(?:фонтан|станці|ст\.\s|км\b|хв))\s*[хx×]?\s+", RegexOptions.IgnoreCase);
            if (m.Success) { int.TryParse(m.Groups[1].Value, out count); seg = seg[m.Length..]; }
            // Назва засобу перед місцем: «бандероль — Оболонь», «бандеролі: Дарниця», «ракета Бровари».
            var wm = Regex.Match(seg, @"^(?:бандерол\w*|ракет\w*|крилат\w*|ціл[ьі]\w*|каб\w*|шахед\w*|реактив\w*|рбпла|бпла)\s*[-—–:]?\s*", RegexOptions.IgnoreCase);
            if (wm.Success) { seg = seg[wm.Length..]; if (seg.Length == 0) continue; }
            // «Новий реактивний Добрянка/Любеч/Славутич» — «Новий» тут про ціль (не «Новий Буг»).
            seg = Regex.Replace(seg, @"^(?:новий|нова|нові|новый|новая|новые)\s+(?=(?:реактив|шахед|бпла|рбпла|дрон|ціл|мопед|ракет))", "", RegexOptions.IgnoreCase);
            seg = Regex.Replace(seg, @"^(?:і\s+)?(?:ще|знову|другий|третій|перший|один|два|три|в районі|у районі|район|рбпла|бпла|шахед\w*|реактив\w*)\s+", "", RegexOptions.IgnoreCase);
            // «Далі Федорівка», «Далее Балашовка», «На Яворницьке», «Розворот На Ховми».
            for (Match lw; (lw = Regex.Match(seg, @"^(\S+)\s+")).Success && LeadWord.IsMatch(lw.Groups[1].Value);) seg = seg[lw.Length..];
            // Хвіст після назви: «Мар'ївка ФПВ», «Степуки курс до вас», «Кушугум Балабине ФПВ низько…».
            seg = Regex.Replace(seg, @"\s+(?:низько|високо|приблизно|йде|летить|прямо|зараз|червоний|жовтий|жовтогарячий|жовтогорячий|помаранчевий|зелений|курс\w*|в бік|у бік|через|повз|фпв|fpv|бпла|молні\w*|ланцет\w*|шахед\w*|реактив\w*|акустика|кружля\w*|в\s+укритт\w*|у\s+укритт\w*|у\s+вас|в\s+вас|до\s+вас|роб[ие]\w*\s+коло)\b.*$", "", RegexOptions.IgnoreCase).Trim(' ', '.', '!', '?');
            // Голий список — це 1–2 слова назви («Оболонь», «Біла Церква»), не речення.
            var words = Regex.Replace(seg, @"\([^)]*\)", "").Split('/')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (seg.Length < 3 || words.Length is 0 or > 2) continue;
            // Назва з великої. З малої — лише справжній н.п. («Бандероль опішня» від ППО Полтава, 28.11).
            if (!char.IsUpper(seg[0]) && !Regex.IsMatch(seg0, @"^\d"))
            {
                if (!PlaceFinder.IsRealName(seg)) continue;
                seg = char.ToUpper(seg[0]) + seg[1..];
            }
            res.Add(new ThreatEvent(kind, obl, hromada ? seg + " ТГ" : seg, count, extra, seg0));
        }
        return res;
    }

    /// Короткий звіт для журналу / бота.
    public string Report(int top = 12)
    {
        lock (_gate)
        {
            var sb = new StringBuilder();
            var act = _stats.Where(p => p.Value.Msgs > 0).OrderByDescending(p => p.Value.Confirmed).ThenByDescending(p => p.Value.Threats).Take(top);
            foreach (var (u, s) in act)
                sb.AppendLine($"@{u}: повідомл. {s.Msgs} · цілей {s.Threats} · підтв. {s.Confirmed} · першим {s.First} · шум {s.Noise + s.News}");
            return sb.ToString();
        }
    }

    /// Найкорисніші канали (бот «📡 Джерела»): хто дав найбільше підтверджених цілей.
    public List<(string user, Stat s)> Top(int top = 8)
    {
        lock (_gate)
            return _stats.Where(p => p.Value.Threats > 0)
                .OrderByDescending(p => p.Value.Confirmed).ThenByDescending(p => p.Value.Threats)
                .Take(top).Select(p => (p.Key, p.Value)).ToList();
    }

    /// JSON для state.sources (застосунок/API).
    public string Json(DateTime now)
    {
        lock (_gate)
        {
            string E(string x) => x.Replace("\\", "\\\\").Replace("\"", "\\\"");
            var act = _stats.Where(p => now - p.Value.Last < TimeSpan.FromHours(24)).ToList();
            var sb = new StringBuilder("{");
            sb.Append("\"catalog\":").Append(SourceCatalog.All.Count);
            sb.Append(",\"active\":").Append(act.Count);
            sb.Append(",\"pending\":").Append(_clusters.Values.Count(c => !c.Confirmed));
            sb.Append(",\"confirmed\":").Append(_clusters.Values.Count(c => c.Confirmed));
            sb.Append(",\"top\":[");
            bool first = true;
            foreach (var (u, s) in act.OrderByDescending(p => p.Value.Confirmed).ThenByDescending(p => p.Value.Threats).Take(15))
            {
                if (!first) sb.Append(',');
                first = false;
                var tier = SourceCatalog.Get(u)?.Label ?? "";
                sb.Append("{\"u\":\"").Append(E(u)).Append("\",\"tier\":\"").Append(E(tier))
                  .Append("\",\"msgs\":").Append(s.Msgs).Append(",\"threats\":").Append(s.Threats)
                  .Append(",\"confirmed\":").Append(s.Confirmed).Append(",\"first\":").Append(s.First)
                  .Append(",\"noise\":").Append(s.Noise + s.News).Append('}');
            }
            sb.Append(']');
            // Повний стан підписок (перевірка «на все підписався?» без доступу до акаунта): без підписки
            // й ті, що підписані, але за добу не написали нічого.
            var missing = SourceCatalog.Missing;
            var silent = SourceCatalog.All.Keys.Where(k => !missing.Contains(k, StringComparer.OrdinalIgnoreCase)
                && !act.Any(a => a.Key.Equals(k, StringComparison.OrdinalIgnoreCase))).OrderBy(k => k);
            sb.Append(",\"missing\":[").Append(string.Join(",", missing.Select(k => $"\"{E(k)}\""))).Append(']');
            sb.Append(",\"silent\":[").Append(string.Join(",", silent.Select(k => $"\"{E(k)}\""))).Append(']');
            sb.Append(",\"ts\":").Append(((DateTimeOffset)now.ToUniversalTime()).ToUnixTimeMilliseconds()).Append('}');
            return sb.ToString();
        }
    }
}
