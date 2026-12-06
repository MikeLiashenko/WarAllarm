import 'dart:async';

import 'package:flutter/foundation.dart';

import '../domain/danger_stars.dart';
import '../domain/situation.dart';
import '../models/map_target.dart';
import '../models/monitored_place.dart';
import '../services/alarm_service.dart';
import '../services/native_bridge.dart';
import 'map_data_controller.dart';
import 'settings_controller.dart';

/// Decides *when* to raise the alarm and drives [AlarmService].
///
/// It watches the live threat data ([MapDataController]) and the user's settings
/// and reacts on its own — no screen has to be open for the logic to run. The
/// severity is measured by distance to the places whose **bell is on** (via
/// [riskOf]) — a muted place never sounds, whichever place is being viewed —
/// not only relative to the fixed home the monitor was started with.
class AlarmController extends ChangeNotifier {
  AlarmController(this._map, this._settings, {AlarmService? service})
      : _svc = service ?? AlarmService() {
    _map.addListener(_reevaluate);
    _settings.addListener(_reevaluate);
    _timer = Timer.periodic(const Duration(seconds: 3), (_) => _reevaluate());
    _reevaluate();
  }

  final MapDataController _map;
  final SettingsController _settings;
  final AlarmService _svc;
  Timer? _timer;

  // --- public state (for the UI) ---------------------------------------------

  bool _ringing = false;
  bool get ringing => _ringing;

  bool _impactRinging = false; // зараз грає сильний сигнал «приліт над домом»
  bool get impactAlarm => _impactRinging;

  bool _ballistic = false; // ☄ тривога саме через загрозу балістики (цілі ще нема)
  bool get ballisticAlarm => _ballistic;
  bool _enemyPpo = false; // 🛡 загрозу балістики щойно зняли: «працює вороже ППО»
  bool get enemyPpo => _enemyPpo;

  bool _nuclearRinging = false; // ☢️ активна радіаційна/ядерна небезпека
  bool get nuclearAlarm => _nuclearRinging;
  bool _nuclearAcked = false; // «Стоп» під час радіаційної небезпеки — тиша до її кінця

  /// 'calm' | 'warn' | 'alarm'
  String _level = 'calm';
  String get level => _level;

  String _title = 'Спокійно';
  String get title => _title;

  String _detail = '';
  String get detail => _detail;

  /// ⭐ Небезпека надворі (0–5) для найнебезпечнішого з обраних місць — на екрані тривоги,
  /// як у боті під «ТРИВОГА поруч». null — на демо/застарілих даних.
  DangerStars? get stars {
    if (_map.isDemo || _map.stale) return null;
    DangerStars? best;
    for (final pl in _map.alarmPlaces) {
      final d = dangerStarsFor(pl, _map.alarmTargets,
          aviation: _map.aviation, ballisticFrom: _map.ballisticAt(pl.lat, pl.lon), ballisticLow: _map.ballisticLowAt(pl.lat, pl.lon));
      if (best == null || d.stars > best.stars) best = d;
    }
    return best;
  }

  /// «Я в укритті — стоп» silences the whole alarm episode: no auto-repeat.
  /// It re-arms only once the danger is over (calm for [_calmToClear]), so the
  /// next, separate attack rings normally.
  bool _silenced = false;
  bool get silenced => _silenced;
  DateTime? _calmSince; // when the level last turned calm (episode end)
  static const _calmToClear = Duration(seconds: 60);

  /// Застосунок на екрані? Згорнутий / екран вимкнено — і ввімкнена фонова тривога (🌙 або 🛰):
  /// своя сирена мовчить, говорить лише фонова служба — з режимом, який обрав користувач
  /// («лише вібрація» — коротко, без звуку). Інакше, поки фонова служба тримає процес живим,
  /// сирена застосунку вила б на повну на вимкненому планшеті (і на нараді).
  bool _foreground = true;
  bool get _bgMuted =>
      !_foreground && (_settings.placesAlarm || _settings.backgroundAlarm);

  void setForeground(bool v) {
    if (v == _foreground) return;
    _foreground = v;
    _reevaluate();
  }

  // --- user actions -----------------------------------------------------------

  /// "Я в укритті / Стоп" — the siren stops and STAYS off for this episode
  /// (no repeat). A new attack after the all-clear rings again.
  void hush() {
    _silenced = true;
    // Радіація — окреме підтвердження: тиша, доки сигнал не зникне.
    if (_nuclearRinging) _nuclearAcked = true;
    _svc.stopAll();
    NativeBridge.silence(); // і фонове сповіщення, якщо воно ще вібрує / звучить
    _ringing = false;
    _impactRinging = false;
    _nuclearRinging = false;
    notifyListeners();
    _reevaluate();
  }

  void resume() {
    _silenced = false;
    notifyListeners();
    _reevaluate();
  }

  /// Play the siren for a few seconds so the user can check sound + vibration
  /// work on their device — without waiting for a real raid. No-op while a real
  /// alarm is already ringing.
  Future<void> testSiren() async {
    if (_ringing) return;
    await _svc.startSiren(
        sound: true,
        vibrate: _settings.vibration,
        volume: _settings.alarmVolume,
        cat: 'shahed');
    await Future<void>.delayed(const Duration(seconds: 5));
    if (!_ringing) await _svc.stopAll();
  }

  // --- core logic -------------------------------------------------------------

  void _reevaluate() {
    // Never alarm on sample/demo data — it must never be mistaken for real —
    // nor on a stale snapshot (monitor down: those targets are history).
    final demo = _map.isDemo || _map.stale;

    // ☢️ Найвищий пріоритет — радіаційна/ядерна небезпека (окремий екран і звук).
    if (_map.nuclear) {
      final acked = _nuclearAcked;
      _title = '☢️ РАДІАЦІЙНА НЕБЕЗПЕКА';
      _detail = _map.nuclearMsg.isNotEmpty
          ? _map.nuclearMsg
          : 'Зайдіть у приміщення, зачиніть вікна й двері.';
      _level = 'alarm';
      if (!acked && !_nuclearRinging) {
        _nuclearRinging = true;
        _impactRinging = false;
        _ringing = true;
        _svc.stopAll();
        _svc.startSiren(
          // Радіація звучить і згорнутою, але «лише вібрація» фонового режиму шанує.
          sound: _settings.soundAlerts && !(_bgMuted && _settings.placesAlarmMode == 'vibrate'),
          vibrate: _settings.vibration,
          volume: 1.0,
          cat: 'nuclear',
          impact: true,
        );
      }
      notifyListeners();
      return;
    }
    if (_nuclearRinging) {
      _nuclearRinging = false;
      _nuclearAcked = false;
      _ringing = false;
      _svc.stopAll();
    }

    // Найсильніший випадок: приліт/над районом за ≤7 км від обраного місця.
    // Після «Стоп» не повторюємо — користувач уже в укритті (епізод заглушено).
    if (!demo && _impactNearHome()) {
      // Згорнуто: тривожила фонова служба — відкривши застосунок, сирену вже не вмикаємо.
      if (_bgMuted) _silenced = true;
      final acked = _silenced;
      if (_bgMuted && _impactRinging) {
        _impactRinging = false;
        _ringing = false;
        _svc.stopAll();
      }
      _calmSince = null; // a strike nearby is never "calm"
      _title = '💥 ПРИЛІТ ПОРУЧ';
      _detail = _impactDetail();
      _level = 'alarm';
      if (!acked && !_impactRinging) {
        _impactRinging = true;
        _ringing = true;
        _svc.stopAll();
        _svc.startSiren(
          sound: _settings.soundAlerts,
          vibrate: _settings.vibration,
          volume: _settings.alarmVolume.clamp(0.7, 1.0),
          cat: 'impact',
          impact: true,
        );
      }
      notifyListeners();
      return;
    }
    // Прилёт минув → повертаємось до звичайної логіки (нижче вирішить рівень).
    if (_impactRinging) {
      _impactRinging = false;
      _ringing = false;
      _svc.stopAll();
    }

    final worst = demo ? null : _worstRisk();

    final score = worst?.score ?? 0;
    final nearestKm = demo ? double.infinity : _nearestKm();
    final radius = _settings.alarmRadiusKm;
    // Тривога — лише коли ціль справді ближче за радіус користувача. Високий «ризик»
    // без цілі поруч — це «Загроза поруч» без сирени (28.11: тривога на Деміївці «шахед ~15 км»
    // при зоні 10 км — спрацював саме ризик ≥ 55 %).
    final targetAlarm = nearestKm <= radius;
    // ☄ Загроза балістики в області обраного місця — теж тривога (ракети ще нема).
    final ball = demo ? null : _ballisticPlace();
    final newLevel = (targetAlarm || ball != null)
        ? 'alarm'
        : (score >= 35 || nearestKm <= radius * 1.7)
            ? 'warn'
            : 'calm';
    _ballistic = !targetAlarm && ball != null;
    // Тривога почалась / триває згорнутою — її вже подала фонова служба (у режимі користувача).
    // Відкриття застосунку не вмикає сирену зверху: «Звук вимкнено до відбою · Увімкнути».
    if (_bgMuted && newLevel == 'alarm') _silenced = true;
    _enemyPpo = !demo && newLevel != 'alarm' && _enemyPpoPlace() != null;

    _title = switch (newLevel) {
      'alarm' => _ballistic ? '☄️ ЗАГРОЗА БАЛІСТИКИ' : 'ТРИВОГА',
      'warn' => 'Загроза поруч',
      _ => _enemyPpo ? '🛡 Працює вороже ППО' : 'Спокійно',
    };
    _detail = _ballistic
        ? '«${ball!.place.name}»${ball.from.isNotEmpty ? ' · район пуску: ${ball.from}' : ''} · '
            'пуску ще немає — будь ближче до укриття'
        : (newLevel == 'calm' && _enemyPpo)
            ? 'Загрозу балістики знято — схоже, це не пуски по нас. До відбою — уважно.'
            : worst == null
                ? ''
                : _describe(worst);

    final sound = _settings.soundAlerts;
    final vibrate = _settings.vibration;
    _svc.setVolume(_settings.alarmVolume); // keep loudness in sync live

    // «Я в укритті — стоп» holds for the whole episode — no repeats.
    final snoozing = _silenced;

    if (newLevel == 'alarm' && !snoozing) {
      if (!_ringing) {
        _ringing = true;
        _svc.startSiren(
            sound: sound,
            vibrate: vibrate,
            volume: _settings.alarmVolume,
            cat: _ballistic ? 'balist' : worst?.top?.cat);
      }
    } else {
      if (_ringing) {
        _ringing = false;
        _svc.stopAll();
      }
      // No "approaching" pings — only the full siren on a real alarm.
    }

    // Episode over → re-arm for the next attack. Only after it has stayed calm
    // for a while: a single empty/partial update must not end the episode.
    if (newLevel == 'calm') {
      _calmSince ??= DateTime.now();
      if (DateTime.now().difference(_calmSince!) >= _calmToClear) {
        _silenced = false;
      }
    } else {
      _calmSince = null;
    }

    if (newLevel != _level) {
      _level = newLevel;
    }
    notifyListeners();
  }

  /// ☄ Перше обране місце, в області якого діє загроза балістики (і район пуску).
  ({MonitoredPlace place, String from})? _ballisticPlace() {
    for (final pl in _map.alarmPlaces) {
      final from = _map.ballisticAt(pl.lat, pl.lon);
      if (from != null) return (place: pl, from: from);
    }
    return null;
  }

  /// 🛡 Обране місце, де загрозу балістики щойно зняли через вороже ППО.
  MonitoredPlace? _enemyPpoPlace() {
    for (final pl in _map.alarmPlaces) {
      if (_map.enemyPpoAt(pl.lat, pl.lon)) return pl;
    }
    return null;
  }

  /// Приліт/над районом (стадія Impact/Overhead) за ≤7 км від обраного місця.
  bool _impactNearHome() {
    for (final pl in _map.alarmPlaces) {
      for (final t in placeThreats(pl, _map.alarmTargets)) {
        final d = t.pdist ?? double.infinity;
        if (d <= 7 && (t.stage == 'Impact' || t.stage == 'Overhead')) return true;
      }
    }
    return false;
  }

  /// Рядок опису для сильного сигналу «приліт поруч».
  String _impactDetail() {
    for (final pl in _map.alarmPlaces) {
      for (final t in placeThreats(pl, _map.alarmTargets)) {
        final d = t.pdist ?? double.infinity;
        if (d <= 7 && (t.stage == 'Impact' || t.stage == 'Overhead')) {
          final where = t.place.isNotEmpty ? ' · ${t.place}' : '';
          return '${t.label} · ${d.round()} км від «${pl.name}»$where';
        }
      }
    }
    return 'Вибух поруч. В укриття, подалі від вікон.';
  }

  /// Nearest target distance (km) to any selected place, or infinity.
  double _nearestKm() {
    var best = double.infinity;
    for (final pl in _map.alarmPlaces) {
      for (final t in placeThreats(pl, _map.alarmTargets)) {
        final d = t.pdist ?? double.infinity;
        if (d < best) best = d;
      }
    }
    return best;
  }

  /// Worst per-place risk across the currently selected places.
  RiskResult? _worstRisk() {
    RiskResult? worst;
    for (final pl in _map.alarmPlaces) {
      final r = riskOf(pl, _map.alarmTargets);
      if (worst == null || r.score > worst.score) worst = r;
    }
    return (worst == null || worst.score <= 0) ? null : worst;
  }

  String _describe(RiskResult r) {
    final MapTarget? t = r.top;
    if (t == null) return r.advice;
    final bits = <String>[
      '${t.label}${t.amount > 1 ? ' ×${t.amount}' : ''}',
      if (t.pdist != null) '${t.pdist!.round()} км від «${r.place.name}»',
      fmtEta(etaNow(t, _map.stateTs)),
      if (t.place.isNotEmpty) t.place,
    ];
    return bits.join(' · ');
  }

  @override
  void dispose() {
    _timer?.cancel();
    _map.removeListener(_reevaluate);
    _settings.removeListener(_reevaluate);
    _svc.dispose();
    super.dispose();
  }
}
