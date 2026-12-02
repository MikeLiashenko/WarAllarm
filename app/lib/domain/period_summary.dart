import '../data/oblast_lookup.dart';
import '../models/monitored_place.dart';
import 'motion.dart' show kmBetween;

/// 📊 Підсумки за довільний період з історії тривог `areaLog/<область>/<день>`
/// (Reader `AreaLog.cs`, джерело — офіційні тривоги районів і сповіщення громад
/// @UkraineAlarmSignal). Рахується на телефоні — сервер не потрібен.
///
/// День: `{"a": [[назва, початокХв, кінецьХв|0, рівень(2 черв/1 жовт), lat?, lon?]],
///        "t": [[хв, тип, місце, lat, lon]]}` — хвилини від епохи Unix (UTC).

/// Коротка назва області: «Харківщина», «Київ».
const Map<String, String> kOblastShort = {
  'Crimea': 'Крим', "Sevastopol'": 'Севастополь', 'Vinnytsya': 'Вінниччина', 'Volyn': 'Волинь',
  "Dnipropetrovs'k": 'Дніпропетровщина', "Donets'k": 'Донеччина', 'Zhytomyr': 'Житомирщина',
  'Transcarpathia': 'Закарпаття', 'Zaporizhzhya': 'Запоріжжя', "Ivano-Frankivs'k": 'Прикарпаття',
  'Kiev': 'Київщина', 'Kirovohrad': 'Кіровоградщина', "Luhans'k": 'Луганщина', "L'viv": 'Львівщина',
  'Mykolayiv': 'Миколаївщина', 'Odessa': 'Одещина', 'Poltava': 'Полтавщина', 'Rivne': 'Рівненщина',
  'Sumy': 'Сумщина', "Ternopil'": 'Тернопільщина', 'Kharkiv': 'Харківщина', 'Kherson': 'Херсонщина',
  "Khmel'nyts'kyy": 'Хмельниччина', 'Cherkasy': 'Черкащина', 'Chernivtsi': 'Буковина',
  'Chernihiv': 'Чернігівщина', 'Kiev City': 'Київ',
};

String oblastShort(String en) => kOblastShort[en] ?? en;

/// Окуповані: тривога там не знімається з 2022 — у підсумках періоду не рахуємо.
const Set<String> _permanent = {'Crimea', "Sevastopol'", "Luhans'k"};

/// Сповіщення громади (як у застосунку UkraineAlarm): тип, місце, точка.
class SummaryNote {
  final DateTime at;
  final String kind; // Drone, Kab, Ballistic, Missile, Shelling, impact
  final String place;
  final String oblast;
  final double lat, lon;
  const SummaryNote(this.at, this.kind, this.place, this.oblast, this.lat, this.lon);
}

class OblastStat {
  final String oblast; // англ. полігон
  final int minutes; // тривога (будь-яка) в межах періоду, хв
  final int redMinutes;
  final int alarms; // районних тривог, що почались у періоді
  const OblastStat(this.oblast, this.minutes, this.redMinutes, this.alarms);
}

class PlaceStat {
  final MonitoredPlace place;
  final int alarms, minutes, red;
  final DateTime? longestStart;
  final int longest;
  const PlaceStat(this.place, this.alarms, this.minutes, this.red, this.longestStart, this.longest);
}

class _S {
  int s, e; // хвилини епохи
  final int lvl;
  _S(this.s, this.e, this.lvl);
}

/// Об'єднання інтервалів → сумарна тривалість і злиті відрізки.
List<(int, int)> _union(Iterable<(int, int)> spans) {
  final l = spans.toList()..sort((a, b) => a.$1.compareTo(b.$1));
  final out = <(int, int)>[];
  for (final x in l) {
    if (out.isNotEmpty && x.$1 <= out.last.$2) {
      if (x.$2 > out.last.$2) out[out.length - 1] = (out.last.$1, x.$2);
    } else {
      out.add(x);
    }
  }
  return out;
}

int _len(List<(int, int)> u) => u.fold(0, (s, x) => s + (x.$2 - x.$1));

class PeriodSummary {
  PeriodSummary._(this.from, this.to);

  final DateTime from, to;
  final List<OblastStat> oblasts = []; // за тривалістю, від найдовшої
  final List<SummaryNote> notes = []; // сповіщення громад у періоді (без дублів)
  final List<int> oblastsByHour = []; // скільки областей під тривогою в кожну годину
  final List<int> redByHour = [];
  final List<PlaceStat> places = [];
  int peakOblasts = 0;
  DateTime? peakAt;
  int raionAlarms = 0;
  int ballisticAlarms = 0; // громад зі сповіщенням про балістику

  int get periodMinutes => to.difference(from).inMinutes;
  int count(String kind) => notes.where((n) => n.kind == kind).length;
  bool get empty => oblasts.isEmpty && notes.isEmpty;

  /// Місця з найбільшою кількістю сповіщень [kind] (вибухи — «impact»).
  List<(String, int)> topPlaces(String kind, [int take = 6]) {
    final m = <String, int>{};
    for (final n in notes.where((n) => n.kind == kind)) {
      m[n.place] = (m[n.place] ?? 0) + 1;
    }
    final l = m.entries.map((e) => (e.key, e.value)).toList()..sort((a, b) => b.$2.compareTo(a.$2));
    return l.take(take).toList();
  }

  static int _min(DateTime t) => t.millisecondsSinceEpoch ~/ 60000;
  static DateTime _at(int m) => DateTime.fromMillisecondsSinceEpoch(m * 60000);

  static String _napo(String s) =>
      s.replaceAll('’', "'").replaceAll('ʼ', "'").replaceAll('`', "'").toLowerCase();

  /// [all] — `areaLog` усіх областей; [places] — мої місця (для їхніх рядків).
  static PeriodSummary compute(
    Map<String, Map<dynamic, dynamic>> all,
    DateTime from,
    DateTime to, {
    List<MonitoredPlace> places = const [],
    DateTime? now,
  }) {
    final r = PeriodSummary._(from, to);
    final f = _min(from), t = _min(to);
    final nowM = _min(now ?? DateTime.now());
    if (t <= f) return r;
    final unions = <String, List<(int, int)>>{};
    final redUnions = <String, List<(int, int)>>{};
    final placeSpans = {for (final p in places) p: <_S>[]};
    final placeRaion = {
      for (final p in places) p: (OblastLookup.raions.nameAt(p.lat, p.lon) ?? '').toLowerCase()
    };
    final seen = <String>{};

    for (final ob in all.entries) {
      final obl = ob.key;
      final spans = <_S>[];
      final units = <String, List<_S>>{};
      for (final day in ob.value.values) {
        if (day is! Map) continue;
        for (final a in (day['a'] as List? ?? const [])) {
          if (a is! List || a.length < 4 || a[1] is! num) continue;
          final s = (a[1] as num).toInt();
          final e0 = (a[2] is num && (a[2] as num) > 0) ? (a[2] as num).toInt() : nowM;
          if (e0 <= f || s >= t) continue;
          final lvl = (a[3] as num?)?.toInt() ?? 2;
          final sp = _S(s, e0 < s ? s : e0, lvl);
          final hasPt = a.length >= 6 && a[4] is num && a[5] is num;
          final name = a[0].toString();
          if (!_permanent.contains(obl)) spans.add(sp);
          // Районна тривога (або місто зі спецстатусом) — одна одиниця для лічильника.
          if (!hasPt || obl == 'Kiev City' || obl == "Sevastopol'") {
            (units[name] ??= []).add(sp);
          }
          for (final p in places) {
            final mine = hasPt
                ? kmBetween(p.lat, p.lon, (a[4] as num).toDouble(), (a[5] as num).toDouble()) <= 12
                : _napo(name) == _napo(placeRaion[p]!);
            if (mine) placeSpans[p]!.add(sp);
          }
        }
        for (final n in (day['t'] as List? ?? const [])) {
          if (n is! List || n.length < 5 || n[0] is! num || n[3] is! num || n[4] is! num) continue;
          final m = (n[0] as num).toInt();
          if (m < f || m > t) continue;
          final kind = n[1].toString(), place = n[2].toString();
          // Те саме сповіщення громади повторюється — рахуємо раз на пів години.
          if (!seen.add('$kind|$place|${m ~/ 30}')) continue;
          r.notes.add(SummaryNote(_at(m), kind, place, obl, (n[3] as num).toDouble(), (n[4] as num).toDouble()));
        }
      }
      if (spans.isEmpty && units.isEmpty) continue;
      List<(int, int)> clip(Iterable<_S> l) =>
          _union(l.map((x) => (x.s < f ? f : x.s, x.e > t ? t : x.e)).where((x) => x.$2 > x.$1));
      final u = clip(spans);
      final red = clip(spans.where((x) => x.lvl >= 2));
      var started = 0;
      for (final l in units.values) {
        // Злиті відрізки одиниці (район): скільки окремих тривог почалось у періоді.
        for (final x in _union(l.map((x) => (x.s, x.e)))) {
          if (x.$1 >= f && x.$1 < t) started++;
        }
      }
      r.raionAlarms += started;
      if (u.isEmpty && started == 0) continue;
      unions[obl] = u;
      redUnions[obl] = red;
      r.oblasts.add(OblastStat(obl, _len(u), _len(red), started));
    }
    r.oblasts.sort((a, b) => b.minutes.compareTo(a.minutes));
    r.notes.sort((a, b) => a.at.compareTo(b.at));
    r.ballisticAlarms = r.notes.where((n) => n.kind == 'Ballistic').length;

    // Пік: скільки областей одночасно (без Києва-міста окремо — він у Київщині).
    final ev = <(int, int)>[];
    for (final e in unions.entries) {
      if (e.key == 'Kiev City') continue;
      for (final x in e.value) {
        ev
          ..add((x.$1, 1))
          ..add((x.$2, -1));
      }
    }
    ev.sort((a, b) => a.$1 != b.$1 ? a.$1.compareTo(b.$1) : a.$2.compareTo(b.$2));
    var cur = 0;
    for (final x in ev) {
      cur += x.$2;
      if (cur > r.peakOblasts) {
        r.peakOblasts = cur;
        r.peakAt = _at(x.$1);
      }
    }

    // По годинах (крок — година; для тижня й довше — 6 год, щоб графік читався).
    final step = (t - f) > 3 * 24 * 60 ? 360 : 60;
    for (var h = f; h < t; h += step) {
      final he = h + step > t ? t : h + step;
      var any = 0, red = 0;
      for (final e in unions.entries) {
        if (e.key == 'Kiev City') continue;
        if (e.value.any((x) => x.$1 < he && x.$2 > h)) any++;
      }
      for (final e in redUnions.entries) {
        if (e.key == 'Kiev City') continue;
        if (e.value.any((x) => x.$1 < he && x.$2 > h)) red++;
      }
      r.oblastsByHour.add(any);
      r.redByHour.add(red);
    }

    for (final p in places) {
      final l = placeSpans[p]!;
      final clipped = l
          .map((x) => _S(x.s < f ? f : x.s, x.e > t ? t : x.e, x.lvl))
          .where((x) => x.e > x.s)
          .toList();
      final u = _union(clipped.map((x) => (x.s, x.e)));
      final red = _union(clipped.where((x) => x.lvl >= 2).map((x) => (x.s, x.e)));
      (int, int)? longest;
      for (final x in u) {
        if (longest == null || x.$2 - x.$1 > longest.$2 - longest.$1) longest = x;
      }
      r.places.add(PlaceStat(p, u.length, _len(u), _len(red), longest == null ? null : _at(longest.$1),
          longest == null ? 0 : longest.$2 - longest.$1));
    }
    return r;
  }

  /// Текст для поширення / копіювання.
  String shareText(String periodLabel) {
    String h(int m) => m >= 60 ? '${m ~/ 60} год${m % 60 > 0 ? ' ${m % 60} хв' : ''}' : '$m хв';
    final b = StringBuffer('📊 Підсумки · $periodLabel\n');
    final real = oblasts.where((o) => o.oblast != 'Kiev City').toList();
    if (real.isEmpty) {
      b.writeln('🟢 Тривог не було.');
    } else {
      b.writeln('🚨 Тривога була в ${real.length} обл. · районних тривог: $raionAlarms');
      b.writeln('⏱ Найдовше: ${real.take(4).map((o) => '${oblastShort(o.oblast)} ${h(o.minutes)}').join(', ')}');
      if (peakAt != null && peakOblasts > 1) {
        b.writeln('📈 Пік: $peakOblasts обл. одночасно о ${_hm(peakAt!)}');
      }
    }
    final kinds = [
      ('Drone', '🛸 БпЛА'),
      ('Kab', '💣 КАБ'),
      ('Ballistic', '☄ Балістика'),
      ('Missile', '🚀 Ракети'),
    ].where((k) => count(k.$1) > 0).map((k) => '${k.$2}: ${count(k.$1)}').toList();
    if (kinds.isNotEmpty) b.writeln('Сповіщень громад — ${kinds.join(' · ')}');
    final imp = count('impact');
    if (imp > 0) {
      b.writeln('💥 Вибухи: $imp — ${topPlaces('impact', 5).map((p) => p.$2 > 1 ? '${p.$1} ×${p.$2}' : p.$1).join(', ')}');
    }
    b.write('\nДжерело: офіційні тривоги й сповіщення громад · WarAlarm');
    return b.toString();
  }
}

String _two(int v) => v.toString().padLeft(2, '0');
String _hm(DateTime t) => '${_two(t.hour)}:${_two(t.minute)}';
