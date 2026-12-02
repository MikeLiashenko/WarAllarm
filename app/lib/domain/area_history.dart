import '../data/oblast_lookup.dart';
import '../models/analytics_row.dart';
import '../models/monitored_place.dart';
import 'motion.dart' show kmBetween;

/// 📈 Історія тривог МІСЦЯ з Firebase `areaLog/<область>/<день>` (Reader `AreaLog.cs`,
/// джерело — офіційні тривоги по районах і громадах з @UkraineAlarmSignal).
///
/// День: `{"a": [[назва, початокХв, кінецьХв|0, рівень(2 черв/1 жовт), lat?, lon?]],
///        "t": [[хв, тип, місце, lat, lon]]}` — хвилини від епохи Unix (UTC).
/// Тривога стосується місця, якщо це його район (за назвою) або громада ближче [cityKm].
/// Перекриття (район + громада) зливаємо — одна тривога, а не дві.

/// Типи сповіщень громад, від найнебезпечнішого.
const _kindRank = ['Ballistic', 'Missile', 'Kab', 'Drone', 'Shelling', 'Unknown'];

String _napo(String s) =>
    s.replaceAll('’', "'").replaceAll('ʼ', "'").replaceAll('`', "'").toLowerCase();

DateTime _at(num min) => DateTime.fromMillisecondsSinceEpoch(min.toInt() * 60000);

String _day(DateTime t) =>
    '${t.year.toString().padLeft(4, '0')}-${t.month.toString().padLeft(2, '0')}-${t.day.toString().padLeft(2, '0')}';

class _Span {
  DateTime start, end;
  int level;
  _Span(this.start, this.end, this.level);
}

/// Записи аналітики для [pl] з вузла області [node] (усі дні). [raion] — район місця
/// (null — визначити за координатами). Тривоги → tag 'alarm' (kind — найнебезпечніше
/// сповіщення поруч під час тривоги, інакше 'Official'); «вибухи» поруч → tag 'impact'.
List<AnalyticsRow> placeRows(
  MonitoredPlace pl,
  Map<dynamic, dynamic>? node, {
  String? raion,
  DateTime? now,
  double cityKm = 12,
  double noteKm = 25,
  double impactKm = 15,
}) {
  if (node == null || node.isEmpty) return const [];
  final r = raion ?? OblastLookup.raions.nameAt(pl.lat, pl.lon);
  final myRaion = r == null ? null : _napo(r);
  final nowT = now ?? DateTime.now();
  final spans = <_Span>[];
  final notes = <(DateTime, String, double)>[]; // час, тип, км до місця
  for (final day in node.values) {
    if (day is! Map) continue;
    for (final a in (day['a'] as List? ?? const [])) {
      if (a is! List || a.length < 4) continue;
      final name = a[0].toString();
      bool mine;
      if (a.length >= 6 && a[4] is num && a[5] is num) {
        mine = kmBetween(pl.lat, pl.lon, (a[4] as num).toDouble(), (a[5] as num).toDouble()) <= cityKm;
      } else {
        mine = myRaion != null && _napo(name) == myRaion;
      }
      if (!mine || a[1] is! num) continue;
      final s = _at(a[1] as num);
      final e = (a[2] is num && (a[2] as num) > 0) ? _at(a[2] as num) : nowT;
      spans.add(_Span(s, e.isBefore(s) ? s : e, (a[3] as num?)?.toInt() ?? 2));
    }
    for (final t in (day['t'] as List? ?? const [])) {
      if (t is! List || t.length < 5 || t[0] is! num || t[3] is! num || t[4] is! num) continue;
      final km = kmBetween(pl.lat, pl.lon, (t[3] as num).toDouble(), (t[4] as num).toDouble());
      if (km <= noteKm) notes.add((_at(t[0] as num), t[1].toString(), km));
    }
  }
  spans.sort((a, b) => a.start.compareTo(b.start));
  final merged = <_Span>[];
  for (final s in spans) {
    if (merged.isNotEmpty && !s.start.isAfter(merged.last.end)) {
      final m = merged.last;
      if (s.end.isAfter(m.end)) m.end = s.end;
      if (s.level > m.level) m.level = s.level;
    } else {
      merged.add(_Span(s.start, s.end, s.level));
    }
  }
  final rows = <AnalyticsRow>[];
  for (final s in merged) {
    // Що загрожувало поруч під час тривоги (за 10 хв до неї — теж).
    var kind = 'Official';
    var best = _kindRank.length;
    for (final n in notes) {
      if (n.$2 == 'impact') continue;
      if (n.$1.isBefore(s.start.subtract(const Duration(minutes: 10))) || n.$1.isAfter(s.end)) continue;
      final rank = _kindRank.indexOf(n.$2);
      final r2 = rank < 0 ? _kindRank.length - 1 : rank;
      if (r2 < best) {
        best = r2;
        kind = n.$2;
      }
    }
    rows.add(AnalyticsRow(
      date: _day(s.start),
      hour: s.start.hour,
      zone: pl.name,
      kind: kind,
      tag: 'alarm',
      minutes: s.end.difference(s.start).inMinutes,
      level: s.level,
    ));
  }
  for (final n in notes) {
    if (n.$2 != 'impact' || n.$3 > impactKm) continue;
    // Тип прильоту — що загрожувало в тривозі, під час якої були вибухи.
    var kind = 'Unknown';
    for (var i = 0; i < merged.length; i++) {
      final s = merged[i];
      if (!n.$1.isBefore(s.start) && !n.$1.isAfter(s.end.add(const Duration(minutes: 15)))) {
        kind = rows[i].kind == 'Official' ? 'Unknown' : rows[i].kind;
        break;
      }
    }
    rows.add(AnalyticsRow(date: _day(n.$1), hour: n.$1.hour, zone: pl.name, kind: kind, tag: 'impact'));
  }
  return rows;
}

/// One official alarm in a raion (merged raion + its hromadas): [end] null — still on.
class RaionAlarm {
  final DateTime start;
  final DateTime? end;
  final int level; // 2 red, 1 yellow
  const RaionAlarm(this.start, this.end, this.level);
  Duration lasted(DateTime now) => (end ?? now).difference(start);
}

/// 📍 The last [take] alarms of [raion] from an oblast's `areaLog` node (all days): raion
/// entries by name plus hromada entries whose point lies in that raion, overlaps merged.
/// Newest first.
List<RaionAlarm> raionAlarms(Map<dynamic, dynamic>? node, String raion, {int take = 15, DateTime? now}) {
  if (node == null || node.isEmpty) return const [];
  final want = _napo(raion);
  final nowT = now ?? DateTime.now();
  final spans = <_Span>[];
  final open = <_Span>{};
  for (final day in node.values) {
    if (day is! Map) continue;
    for (final a in (day['a'] as List? ?? const [])) {
      if (a is! List || a.length < 4 || a[1] is! num) continue;
      bool mine;
      if (a.length >= 6 && a[4] is num && a[5] is num) {
        final la = (a[4] as num).toDouble(), lo = (a[5] as num).toDouble();
        final r = cityAsRaion(la, lo) ?? OblastLookup.raions.nameAt(la, lo);
        mine = r != null && _napo(r) == want;
      } else {
        mine = _napo(a[0].toString()) == want;
      }
      if (!mine) continue;
      final s = _at(a[1] as num);
      final ongoing = !(a[2] is num && (a[2] as num) > 0);
      final e = ongoing ? nowT : _at(a[2] as num);
      final sp = _Span(s, e.isBefore(s) ? s : e, (a[3] as num?)?.toInt() ?? 2);
      spans.add(sp);
      if (ongoing) open.add(sp);
    }
  }
  // Зливаємо перекриття лише одного рівня: жовта й червона — різні тривоги; жовта, яку цілком
  // накрила червона, — не окремий рядок.
  List<(_Span, bool)> merge(int lv) {
    final out = <(_Span, bool)>[];
    for (final s in spans.where((x) => (x.level >= 2 ? 2 : 1) == lv).toList()..sort((a, b) => a.start.compareTo(b.start))) {
      if (out.isNotEmpty && !s.start.isAfter(out.last.$1.end)) {
        final m = out.last.$1;
        if (s.end.isAfter(m.end)) m.end = s.end;
        if (open.contains(s)) out[out.length - 1] = (m, true);
      } else {
        out.add((_Span(s.start, s.end, lv), open.contains(s)));
      }
    }
    return out;
  }

  final red = merge(2);
  final yellow = merge(1)
      .where((y) => !red.any((r) => !r.$1.start.isAfter(y.$1.start) && !y.$1.end.isAfter(r.$1.end)))
      .toList();
  final all = [...red, ...yellow]..sort((a, b) => b.$1.start.compareTo(a.$1.start));
  return [
    for (final (s, on) in all.take(take)) RaionAlarm(s.start, on ? null : s.end, s.level),
  ];
}

/// «2 год 15 хв», «45 хв», «3 дн 4 год».
String fmtSpan(Duration d) {
  final m = d.inMinutes;
  if (m < 1) return '<1 хв';
  if (m < 60) return '$m хв';
  final h = m ~/ 60, mm = m % 60;
  if (h < 24) return mm == 0 ? '$h год' : '$h год $mm хв';
  final days = h ~/ 24;
  // Окуповані (Луганщина, Крим): тривога з 2022 — роки й місяці, а не «1335 дн 18 год».
  if (days >= 365) {
    final y = days ~/ 365, mo = (days % 365) ~/ 30;
    return mo == 0 ? '$y р.' : '$y р. $mo міс';
  }
  if (days >= 30) return '${days ~/ 30} міс ${days % 30} дн';
  return '$days дн ${h % 24} год';
}
