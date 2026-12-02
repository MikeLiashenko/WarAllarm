import 'dart:ui' show Color;

import '../services/rtdb_service.dart';

/// 🎯 Ціль із журналу цілей сервера (`targetLog/<день>`, Reader `TargetLog.cs`) —
/// ті самі типи, що на карті ночі бота: шахеди, реактивні, крилаті, балістика…
class TargetPoint {
  final DateTime at;
  final String cat;
  final int n;
  final String place;
  final bool approx; // місце — лише область (центр), не місто
  final double lat, lon;
  final double? oLat, oLon; // звідки (балістика: район пуску)
  const TargetPoint(this.at, this.cat, this.n, this.place, this.approx, this.lat, this.lon, [this.oLat, this.oLon]);
}

/// Тип цілі: назва, колір, порядок малювання (нижчі — під вищими).
class TargetCat {
  final String id, name;
  final Color color;
  final double r;
  const TargetCat(this.id, this.name, this.color, this.r);
}

// Кольори — як на карті ночі бота (MapImage.CatColor).
const List<TargetCat> kTargetCats = [
  TargetCat('shahed', 'Шахеди', Color(0xFFFFE14D), 2.2),
  TargetCat('jet', 'Реактивні БпЛА', Color(0xFFFF9124), 2.6),
  TargetCat('fpv', 'FPV', Color(0xFF2DD4BF), 2.2),
  TargetCat('kab', 'КАБ', Color(0xFFC77DFF), 3.0),
  TargetCat('avia', 'Авіація', Color(0xFF7DD3FC), 3.0),
  TargetCat('banderol', 'Бандеролі', Color(0xFFFF7A3C), 3.0),
  TargetCat('cruise', 'Крилаті ракети', Color(0xFFFF5FA2), 3.2),
  TargetCat('hyper', 'Циркон / Кинджал', Color(0xFF3FD0FF), 3.6),
  TargetCat('balist', 'Балістика', Color(0xFFFF3B30), 3.6),
  TargetCat('launch', 'Пуски шахедів', Color(0xFFE0E0E0), 4.0),
];

TargetCat? targetCat(String id) {
  for (final c in kTargetCats) {
    if (c.id == id) return c;
  }
  return null;
}

/// Завантаження журналу цілей за дні періоду. Минулі дні кешуються назавжди,
/// сьогоднішній — на 10 хв (сервер перебудовує його раз на 10 хв).
class TargetLogRepo {
  TargetLogRepo._();
  static final Map<String, List<TargetPoint>?> _days = {};
  static final Map<String, DateTime> _at = {};
  static final Map<String, Future<List<TargetPoint>?>> _inflight = {};

  static String _key(DateTime d) =>
      '${d.year}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';

  /// null — журналу ще немає (сервер не оновлено / помилка), інакше точки в межах періоду.
  static Future<List<TargetPoint>?> load(RtdbService db, DateTime from, DateTime to) async {
    final out = <TargetPoint>[];
    var any = false;
    final today = DateTime.now();
    final days = <DateTime>[];
    for (var d = DateTime(from.year, from.month, from.day); !d.isAfter(to); d = DateTime(d.year, d.month, d.day + 1)) {
      days.add(d);
    }
    final res = await Future.wait(days.map((d) {
      final k = _key(d);
      final isToday = d.year == today.year && d.month == today.month && d.day == today.day;
      final fresh = _at[k] != null &&
          ((!isToday && _days[k] != null) || DateTime.now().difference(_at[k]!) < const Duration(minutes: 10));
      if (fresh && _days.containsKey(k)) return Future.value(_days[k]);
      return _inflight[k] ??= _fetch(db, k).whenComplete(() {
        _inflight.remove(k); // не повертати Future з колбеку — інакше whenComplete чекає сам на себе
      });
    }));
    for (final l in res) {
      if (l == null) continue;
      any = true;
      out.addAll(l.where((p) => !p.at.isBefore(from) && !p.at.isAfter(to)));
    }
    return any ? out : null;
  }

  static Future<List<TargetPoint>?> _fetch(RtdbService db, String k) async {
    try {
      final v = await db.getOnce('targetLog/$k');
      final l = <TargetPoint>[];
      if (v is Map && v['p'] is List) {
        for (final r in v['p'] as List) {
          if (r is! List || r.length < 6 || r[0] is! num || r[4] is! num || r[5] is! num) continue;
          var place = r[3].toString();
          final approx = place.endsWith('*');
          if (approx) place = place.substring(0, place.length - 1);
          l.add(TargetPoint(
            DateTime.fromMillisecondsSinceEpoch((r[0] as num).toInt() * 60000),
            r[1].toString(),
            (r[2] as num?)?.toInt() ?? 1,
            place,
            approx,
            (r[4] as num).toDouble(),
            (r[5] as num).toDouble(),
            r.length >= 8 && r[6] is num ? (r[6] as num).toDouble() : null,
            r.length >= 8 && r[7] is num ? (r[7] as num).toDouble() : null,
          ));
        }
      }
      final res = v == null ? null : l;
      _days[k] = res;
      _at[k] = DateTime.now();
      return res;
    } catch (_) {
      return null;
    }
  }
}
