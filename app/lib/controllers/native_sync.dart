import 'dart:async';

import '../data/oblast_lookup.dart';
import '../domain/situation.dart' show placeThreats;
import '../models/map_target.dart';
import '../services/native_bridge.dart';
import 'alarm_controller.dart';
import 'map_data_controller.dart';
import 'settings_controller.dart';

/// Keeps the native side (Android) in step with the app: the places / radius the
/// background alarm and the widgets watch, and what the home-screen widgets show.
class NativeSync {
  NativeSync(this._map, this._settings, this._alarm) {
    if (!NativeBridge.supported) return;
    _map.addListener(_poke);
    _settings.addListener(_poke);
    _alarm.addListener(_poke);
    _poke();
  }

  final MapDataController _map;
  final SettingsController _settings;
  final AlarmController _alarm;
  Timer? _t;
  String _cfgKey = '';

  void _poke() => _t ??= Timer(const Duration(seconds: 2), () {
        _t = null;
        _sync();
      });

  List<NativePlace> places() => [
        for (final p in _map.alarmPlaces.where((p) => p.id != 'here'))
          NativePlace(p.name, p.lat, p.lon, OblastLookup.raions.nameAt(p.lat, p.lon) ?? '',
              OblastLookup.instance.nameAt(p.lat, p.lon) ?? ''),
      ];

  void _sync() {
    final ps = places();
    final key = '${ps.map((p) => '${p.name}@${p.lat},${p.lon}').join(';')}|${_settings.alarmRadiusKm}|'
        '${_settings.placesAlarmMode}|${_settings.placesAlarmOfficial}';
    if (key != _cfgKey) {
      _cfgKey = key;
      NativeBridge.configure(
          places: ps,
          radiusKm: _settings.alarmRadiusKm,
          mode: _settings.placesAlarmMode,
          official: _settings.placesAlarmOfficial);
    }
    // 🏠 Віджети — те саме, що «Зараз».
    if (!_map.fresh) return;
    final first = _map.alarmPlaces.isEmpty ? null : _map.alarmPlaces.first;
    final near = first == null ? <MapTarget>[] : (placeThreats(first, _map.alarmTargets)
      ..sort((a, b) => (a.pdist ?? 1e9).compareTo(b.pdist ?? 1e9)));
    String line(MapTarget t) =>
        '${t.label}${t.amount > 1 ? ' ×${t.amount}' : ''} — ${(t.pdist ?? 0).round()} км${t.place.isNotEmpty ? ' · ${t.place}' : ''}';
    final level = _alarm.level == 'alarm' ? 'alarm' : _alarm.level == 'warn' ? 'warn' : 'calm';
    NativeBridge.widget(
      level: level,
      title: switch (level) {
        'alarm' => '🔴 ${_alarm.title}',
        'warn' => '⚠️ ${_alarm.title}',
        _ => '🟢 ${_alarm.title}',
      },
      place: first?.name ?? '',
      detail: near.isEmpty ? 'Цілей у повітрі не видно' : line(near.first),
      near: near.isEmpty ? '' : '${(near.first.pdist ?? 0).round()} км',
      lines: [for (final t in near.take(4)) line(t)],
    );
  }

  void dispose() {
    _t?.cancel();
    _map.removeListener(_poke);
    _settings.removeListener(_poke);
    _alarm.removeListener(_poke);
  }
}
