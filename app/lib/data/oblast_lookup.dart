import 'dart:convert';

import 'ukraine_oblasts.dart';
import 'ukraine_raions.dart';

/// Point-in-oblast lookup over the same polygon set the map draws
/// ([kOblastsJson]). Used to attach the official (red/yellow) alert level of a
/// place's oblast to its attack-probability estimate.
/// Назви полігонів областей (англ., як у [kOblastsJson]) → українською для підписів.
const Map<String, String> kOblastUa = {
  'Crimea': 'АР Крим', "Sevastopol'": 'Севастополь', 'Vinnytsya': 'Вінницька обл.', 'Volyn': 'Волинська обл.',
  "Dnipropetrovs'k": 'Дніпропетровська обл.', "Donets'k": 'Донецька обл.', 'Zhytomyr': 'Житомирська обл.',
  'Transcarpathia': 'Закарпатська обл.', 'Zaporizhzhya': 'Запорізька обл.', "Ivano-Frankivs'k": 'Івано-Франківська обл.',
  'Kiev': 'Київська обл.', 'Kirovohrad': 'Кіровоградська обл.', "Luhans'k": 'Луганська обл.', "L'viv": 'Львівська обл.',
  'Mykolayiv': 'Миколаївська обл.', 'Odessa': 'Одеська обл.', 'Poltava': 'Полтавська обл.', 'Rivne': 'Рівненська обл.',
  'Sumy': 'Сумська обл.', "Ternopil'": 'Тернопільська обл.', 'Kharkiv': 'Харківська обл.', 'Kherson': 'Херсонська обл.',
  "Khmel'nyts'kyy": 'Хмельницька обл.', 'Cherkasy': 'Черкаська обл.', 'Chernivtsi': 'Чернівецька обл.',
  'Chernihiv': 'Чернігівська обл.', 'Kiev City': 'м. Київ',
};

class OblastLookup {
  OblastLookup._(this._polys);

  final List<_Poly> _polys;

  static OblastLookup? _instance;
  static OblastLookup get instance => _instance ??= _build(kOblastsJson);

  /// The same lookup over raion (district) polygons — names are 'X район', as in
  /// the official alert feed. For «is this point under an alarm» on partial oblasts.
  static OblastLookup? _raions;
  static OblastLookup get raions => _raions ??= _build(kRaionsJson);

  static OblastLookup _build(String json) {
    final raw = jsonDecode(json) as List<dynamic>;
    final polys = <_Poly>[];
    for (final o in raw) {
      if (o is! Map) continue;
      final name = (o['n'] ?? '').toString();
      final rings = <List<List<double>>>[];
      for (final r in (o['r'] as List<dynamic>? ?? const [])) {
        final ring = <List<double>>[];
        for (final p in (r as List<dynamic>)) {
          ring.add([(p[0] as num).toDouble(), (p[1] as num).toDouble()]);
        }
        if (ring.length >= 3) rings.add(ring);
      }
      if (rings.isNotEmpty) polys.add(_Poly(name, rings));
    }
    return OblastLookup._(polys);
  }

  /// Усі полігони: (англ. назва, кільця [точка][lon,lat]) — для власних мап (Підсумки).
  Iterable<(String, List<List<List<double>>>)> get shapes => _polys.map((p) => (p.name, p.rings));

  /// Is [lat],[lon] inside the oblast polygon called [name]? (One polygon only —
  /// cheap enough to call along a whole route.)
  bool contains(String name, double lat, double lon) {
    for (final poly in _polys) {
      if (poly.name != name) continue;
      var inside = false;
      for (final ring in poly.rings) {
        for (var i = 0, j = ring.length - 1; i < ring.length; j = i++) {
          final xi = ring[i][0], yi = ring[i][1];
          final xj = ring[j][0], yj = ring[j][1];
          if (((yi > lat) != (yj > lat)) && (lon < (xj - xi) * (lat - yi) / (yj - yi) + xi)) inside = !inside;
        }
      }
      return inside;
    }
    return false;
  }

  /// Українська назва області точки («Харківська обл.», «м. Київ») — для підпису місця.
  static String? uaNameAt(double lat, double lon) {
    final en = instance.nameAt(lat, lon);
    return en == null ? null : kOblastUa[en];
  }

  /// English polygon name of the oblast containing [lat],[lon], or null.
  /// Even-odd across all rings handles the Kyiv-oblast hole automatically.
  String? nameAt(double lat, double lon) {
    for (final poly in _polys) {
      if (!poly.mayContain(lat, lon)) continue;
      var inside = false;
      for (final ring in poly.rings) {
        for (var i = 0, j = ring.length - 1; i < ring.length; j = i++) {
          final xi = ring[i][0], yi = ring[i][1];
          final xj = ring[j][0], yj = ring[j][1];
          final intersect = ((yi > lat) != (yj > lat)) &&
              (lon < (xj - xi) * (lat - yi) / (yj - yi) + xi);
          if (intersect) inside = !inside;
        }
      }
      if (inside) return poly.name;
    }
    return null;
  }
}

/// Місто зі спецстатусом під точкою («Київ», «Севастополь») — у нього немає району, тож історія
/// тривог міста — його власні записи (`areaLog/Kiev City`).
String? cityAsRaion(double lat, double lon) => switch (OblastLookup.instance.nameAt(lat, lon)) {
      'Kiev City' => 'Київ',
      "Sevastopol'" => 'Севастополь',
      _ => null,
    };

class _Poly {
  final String name;
  final List<List<List<double>>> rings; // [ring][point][lon,lat]
  _Poly(this.name, this.rings) {
    for (final r in rings) {
      for (final p in r) {
        if (p[0] < _minLon) _minLon = p[0];
        if (p[0] > _maxLon) _maxLon = p[0];
        if (p[1] < _minLat) _minLat = p[1];
        if (p[1] > _maxLat) _maxLat = p[1];
      }
    }
  }

  // Bounding box — route checks probe hundreds of points per target.
  double _minLon = 999, _maxLon = -999, _minLat = 999, _maxLat = -999;
  bool mayContain(double lat, double lon) =>
      lat >= _minLat && lat <= _maxLat && lon >= _minLon && lon <= _maxLon;
}
