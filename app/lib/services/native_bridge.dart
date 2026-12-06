import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';

/// State of the native «Фонова тривога» (PlacesWatchService.kt).
class BgStatus {
  final bool enabled, running, battery, notify;
  const BgStatus({this.enabled = false, this.running = false, this.battery = false, this.notify = true});
  factory BgStatus.fromMap(Object? m) => m is Map
      ? BgStatus(
          enabled: m['enabled'] == true,
          running: m['running'] == true,
          battery: m['battery'] == true,
          notify: m['notify'] != false,
        )
      : const BgStatus();
}

/// A place the background alarm / widgets watch: point + its raion and oblast (polygon) names.
class NativePlace {
  final String name, raion, oblast;
  final double lat, lon;
  const NativePlace(this.name, this.lat, this.lon, this.raion, this.oblast);
  Map<String, Object> toJson() => {'n': name, 'lat': lat, 'lon': lon, 'r': raion, 'o': oblast};
}

/// 🌙 «Фонова тривога» по моїх місцях + 🏠 віджети (Android, own Kotlin — no plugin).
/// Every call is guarded: a device that rejects it can never take the app down.
class NativeBridge {
  static const _ch = MethodChannel('waralarm/bg');
  static bool get supported => !kIsWeb && defaultTargetPlatform == TargetPlatform.android;

  static Future<BgStatus> _call(String m, [Object? args]) async {
    if (!supported) return const BgStatus();
    try {
      return BgStatus.fromMap(await _ch.invokeMethod<Object?>(m, args));
    } catch (_) {
      return const BgStatus();
    }
  }

  static Map<String, Object?> _cfg(List<NativePlace>? places, double? radiusKm, String? mode, bool? official) => {
        if (places != null) 'places': jsonEncode([for (final p in places) p.toJson()]),
        'radius': ?radiusKm,
        'mode': ?mode,
        'official': ?official,
      };

  static Future<BgStatus> status() => _call('status');

  static Future<BgStatus> enable({required List<NativePlace> places, required double radiusKm, String mode = 'sound', bool official = true}) =>
      _call('enable', _cfg(places, radiusKm, mode, official));

  static Future<BgStatus> disable() => _call('disable');

  /// Places / radius / mode — also used by the widgets' own refresh, so sent even when the alarm is off.
  static Future<void> configure({List<NativePlace>? places, double? radiusKm, String? mode, bool? official}) async {
    if (!supported) return;
    try {
      await _ch.invokeMethod('config', _cfg(places, radiusKm, mode, official));
    } catch (_) {}
  }

  /// Гасить фонові сповіщення тривоги (🌙 і 🛰), що ще вібрують / звучать — «Стоп» у застосунку.
  static void silence() {
    if (!supported) return;
    _ch.invokeMethod('silence').catchError((_) => null);
  }

  static Future<void> openBatterySettings() async {
    if (!supported) return;
    try {
      await _ch.invokeMethod('battery');
    } catch (_) {}
  }

  static String _lastWidget = '';

  /// 🏠 What the home-screen widgets show (only sent when it changed).
  static void widget({
    required String level,
    required String title,
    required String place,
    required String detail,
    String near = '',
    List<String> lines = const [],
  }) {
    if (!supported) return;
    final m = {'level': level, 'title': title, 'place': place, 'detail': detail, 'near': near, 'lines': lines};
    final key = jsonEncode(m);
    if (key == _lastWidget) return;
    _lastWidget = key;
    _ch.invokeMethod('widget', m).catchError((_) => null);
  }
}
