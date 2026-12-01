import 'package:flutter/foundation.dart';
import 'package:uuid/uuid.dart';

import '../data/oblast_lookup.dart';
import '../models/saved_place.dart';
import '../services/local_store.dart';

/// Manages the user's saved monitoring locations, persisted locally.
class PlacesController extends ChangeNotifier {
  PlacesController(this._store) {
    _load();
  }

  static const _key = 'saved_places';
  final LocalStore _store;
  final _uuid = const Uuid();

  List<SavedPlace> _places = [];
  List<SavedPlace> get places => List.unmodifiable(_places);

  void _load() {
    final rows = _store.readJsonList(_key);
    if (rows.isEmpty) {
      _places = _seed();
      _persist();
    } else {
      _places = rows.map(SavedPlace.fromJson).map(_localize).toList();
      _persist();
    }
    notifyListeners();
  }

  // Перші версії зберігали стартові місця англійською («Kharkiv», «Kharkiv Oblast») — і так їх показували
  // в застосунку й у тривозі («Шахед · 14 км від «Kharkiv»»). Тепер — українською, область — з координат.
  static const _uaNames = {'Kharkiv': 'Харків', 'Kyiv': 'Київ', 'Kiev': 'Київ'};
  SavedPlace _localize(SavedPlace p) {
    final name = _uaNames[p.name] ?? p.name;
    final region = p.region.isEmpty || RegExp(r'^[A-Za-z]').hasMatch(p.region)
        ? (OblastLookup.uaNameAt(p.lat, p.lng) ?? '')
        : p.region;
    return name == p.name && region == p.region ? p : p.copyWith(name: name, region: region);
  }

  Future<void> add({
    required String name,
    required String region,
    required double lat,
    required double lng,
  }) async {
    _places.add(SavedPlace(
      id: _uuid.v4(),
      name: name,
      region: region.isNotEmpty ? region : (OblastLookup.uaNameAt(lat, lng) ?? ''),
      lat: lat,
      lng: lng,
    ));
    await _persist();
    notifyListeners();
  }

  Future<void> remove(String id) async {
    _places.removeWhere((p) => p.id == id);
    await _persist();
    notifyListeners();
  }

  Future<void> toggleNotify(String id) async {
    final i = _places.indexWhere((p) => p.id == id);
    if (i == -1) return;
    _places[i] = _places[i].copyWith(notify: !_places[i].notify);
    await _persist();
    notifyListeners();
  }

  Future<void> _persist() =>
      _store.writeJsonList(_key, _places.map((p) => p.toJson()).toList());

  List<SavedPlace> _seed() => [
        SavedPlace(
          id: _uuid.v4(),
          name: 'Харків',
          region: 'Харківська обл.',
          lat: 49.9935,
          lng: 36.2304,
        ),
        SavedPlace(
          id: _uuid.v4(),
          name: 'Київ',
          region: 'м. Київ',
          lat: 50.4501,
          lng: 30.5234,
          notify: false,
        ),
      ];
}
