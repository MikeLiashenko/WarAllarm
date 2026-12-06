import 'package:flutter/foundation.dart' show TargetPlatform, defaultTargetPlatform, kIsWeb;

import 'package:flutter/material.dart';
import 'package:provider/provider.dart';

import '../controllers/native_sync.dart';
import '../services/native_bridge.dart';

import '../controllers/alarm_controller.dart';
import '../controllers/map_data_controller.dart';
import '../controllers/settings_controller.dart';
import '../controllers/theme_controller.dart';
import '../models/monitored_place.dart';
import '../widgets/ui_kit.dart';
import '../services/ai_service.dart';
import '../services/background_alarm.dart';
import '../theme/app_colors.dart';
import '../widgets/glass_container.dart';
import '../widgets/section_header.dart';
import 'home_shell.dart';

class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    final map = context.watch<MapDataController>();

    return PageBody(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Налаштування',
            subtitle: 'Тривога, сповіщення, вигляд',
            icon: Icons.tune_rounded,
            iconColor: AppColors.textSecondary,
          ),
          const SizedBox(height: 18),

          _Group(
            title: 'Профіль',
            children: [
              _NameField(
                value: s.displayName,
                onChanged: s.setDisplayName,
              ),
            ],
          ),
          const SizedBox(height: 14),

          _Group(
            title: 'Сповіщення',
            children: [
              _ToggleRow(
                icon: Icons.notifications_active_rounded,
                title: 'Push-сповіщення',
                subtitle: 'Отримувати тривоги на цьому пристрої',
                value: s.pushNotifications,
                onChanged: s.setPush,
              ),
              _ToggleRow(
                icon: Icons.volume_up_rounded,
                title: 'Звук тривоги',
                subtitle: 'Сирена при новій загрозі',
                value: s.soundAlerts,
                onChanged: s.setSound,
              ),
              _ToggleRow(
                icon: Icons.vibration_rounded,
                title: 'Вібрація',
                subtitle: 'Вібрувати при активній загрозі',
                value: s.vibration,
                onChanged: s.setVibration,
              ),
              _ToggleRow(
                icon: Icons.crisis_alert_rounded,
                title: 'Лише загрози',
                subtitle: 'Ховати в стрічці все, що не є загрозою',
                value: s.threatOnly,
                onChanged: s.setThreatOnly,
                accent: AppColors.threat,
              ),
              const _VolumeSlider(),
              const _TestSirenButton(),
            ],
          ),
          const SizedBox(height: 14),

          if (!kIsWeb && defaultTargetPlatform == TargetPlatform.android) ...[
            _Group(
              title: '🌙 Фонова тривога',
              children: const [_PlacesAlarmToggle()],
            ),
            const SizedBox(height: 14),
            _Group(
              title: '🛰 Геопозиція у фоні',
              children: const [_BackgroundAlarmToggle()],
            ),
            const SizedBox(height: 14),
          ],

          _Group(
            title: 'Тривога та карта',
            children: const [
              _AlarmRadiusSlider(),
              _AudibilitySetting(),
            ],
          ),
          const SizedBox(height: 14),

          _Group(
            title: 'Асистент ШІ',
            children: [
              if (s.keyFromSecrets)
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 8, 16, 4),
                  child: Container(
                    padding: const EdgeInsets.all(12),
                    decoration: BoxDecoration(
                      color: AppColors.safeSoft,
                      borderRadius: BorderRadius.circular(12),
                    ),
                    child: Row(
                      children: [
                        Icon(Icons.check_circle_rounded,
                            color: AppColors.safe, size: 20),
                        const SizedBox(width: 10),
                        Expanded(
                          child: Text(
                            'Ключ ШІ взято з secrets.local.txt (${AiService.providerLabel(s.aiApiKey)}). '
                            'Нижче можна перевизначити для цього пристрою.',
                            style: TextStyle(
                                fontSize: 12.5, color: AppColors.textSecondary),
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
              _AiKeyField(
                value: s.keyFromSecrets ? '' : s.aiApiKey,
                onChanged: s.setAiApiKey,
              ),
              _AiModelField(
                value: s.keyFromSecrets ? '' : s.aiModel,
                apiKey: s.aiApiKey,
                onChanged: s.setAiModel,
              ),
              Padding(
                padding: EdgeInsets.fromLTRB(16, 2, 16, 10),
                child: Text(
                  'Ключ Anthropic (sk-ant-…) або Google (AIza…/AQ…) вмикає '
                  'повноцінного асистента у вкладці ШІ. Зберігається лише на цьому пристрої.',
                  style: TextStyle(fontSize: 12, color: AppColors.textMuted),
                ),
              ),
            ],
          ),
          const SizedBox(height: 14),

          _Group(
            title: 'Дані',
            children: [
              _ToggleRow(
                icon: Icons.science_rounded,
                title: 'Демо-дані',
                subtitle: map.live
                    ? 'Підключено до монітора — реальні дані'
                    : 'Показувати приклад загроз (вимкни для чистого екрана)',
                value: map.showDemo,
                onChanged: map.setShowDemo,
                accent: AppColors.warn,
              ),
            ],
          ),
          const SizedBox(height: 14),

          _Group(
            title: 'Вигляд',
            children: [
              _ToggleRow(
                icon: Icons.dark_mode_rounded,
                title: 'Темна тема',
                subtitle: 'Темний вигляд додатку',
                value: context.watch<ThemeController>().dark,
                onChanged: (v) =>
                    context.read<ThemeController>().setDark(v),
              ),
              _ToggleRow(
                icon: Icons.view_agenda_rounded,
                title: 'Компактна стрічка',
                subtitle: 'Щільніший список подій',
                value: s.compactFeed,
                onChanged: s.setCompactFeed,
              ),
              _ToggleRow(
                icon: Icons.screen_lock_portrait_rounded,
                title: 'Не вимикати екран',
                subtitle: 'Під час активної тривоги екран не гасне',
                value: s.keepScreenOn,
                onChanged: s.setKeepScreenOn,
              ),
            ],
          ),
          const SizedBox(height: 14),

          _Group(
            title: 'Про застосунок',
            children: const [
              _InfoRow(label: 'Версія', value: kAppVersion),
              _InfoRow(label: 'Дані', value: 'Монітори · офіційні тривоги'),
              _InfoRow(label: 'Оновлення', value: 'Наживо'),
              _InfoRow(label: 'Платформи', value: 'Android · Windows · Web'),
            ],
          ),
          const SizedBox(height: 90),
        ],
      ),
    );
  }
}

/// Версія застосунку для «Про застосунок» — тримати в лад із `version:` у pubspec.yaml.
const String kAppVersion = '1.3.11';

class _VolumeSlider extends StatelessWidget {
  const _VolumeSlider();

  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    final pct = (s.alarmVolume * 100).round();
    return Padding(
      padding: const EdgeInsets.fromLTRB(12, 4, 12, 2),
      child: Row(
        children: [
          IconTile(Icons.graphic_eq_rounded, color: AppColors.primary, size: 40),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Text('Гучність сирени',
                        style: TextStyle(
                            fontSize: 14.5,
                            fontWeight: FontWeight.w600,
                            color: AppColors.textPrimary)),
                    const Spacer(),
                    Text('$pct%',
                        style: TextStyle(
                            fontSize: 13,
                            fontWeight: FontWeight.w700,
                            color: AppColors.primaryDark)),
                  ],
                ),
                Slider(
                  value: s.alarmVolume.clamp(0.0, 1.0),
                  min: 0.0,
                  max: 1.0,
                  divisions: 20,
                  activeColor: AppColors.primary,
                  label: '$pct%',
                  onChanged: (v) =>
                      context.read<SettingsController>().setAlarmVolume(v),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _SettingSlider extends StatelessWidget {
  const _SettingSlider({
    required this.icon,
    required this.title,
    required this.value,
    required this.min,
    required this.max,
    required this.divisions,
    required this.valueLabel,
    required this.onChanged,
  });
  final IconData icon;
  final String title;
  final double value, min, max;
  final int divisions;
  final String valueLabel;
  final ValueChanged<double> onChanged;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(12, 4, 12, 2),
      child: Row(
        children: [
          IconTile(icon, color: AppColors.primary, size: 40),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Text(title,
                        style: TextStyle(
                            fontSize: 14.5,
                            fontWeight: FontWeight.w600,
                            color: AppColors.textPrimary)),
                    const Spacer(),
                    Text(valueLabel,
                        style: TextStyle(
                            fontSize: 13,
                            fontWeight: FontWeight.w700,
                            color: AppColors.primaryDark)),
                  ],
                ),
                Slider(
                  value: value.clamp(min, max),
                  min: min,
                  max: max,
                  divisions: divisions,
                  activeColor: AppColors.primary,
                  label: valueLabel,
                  onChanged: onChanged,
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _AlarmRadiusSlider extends StatelessWidget {
  const _AlarmRadiusSlider();
  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    return _SettingSlider(
      icon: Icons.crisis_alert_rounded,
      title: 'Радіус тривоги',
      value: s.alarmRadiusKm,
      min: 5,
      max: 100,
      divisions: 19,
      valueLabel: '${s.alarmRadiusKm.round()} км',
      onChanged: (v) => context.read<SettingsController>().setAlarmRadiusKm(v),
    );
  }
}

class _AudibilitySetting extends StatelessWidget {
  const _AudibilitySetting();
  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    return Column(
      children: [
        _ToggleRow(
          icon: Icons.hearing_rounded,
          title: 'Радіус чутності на карті',
          subtitle: 'Коло навколо дому — що ти реально почуєш',
          value: s.showAudibility,
          onChanged: context.read<SettingsController>().setShowAudibility,
        ),
        if (s.showAudibility)
          _SettingSlider(
            icon: Icons.graphic_eq_rounded,
            title: 'Радіус чутності',
            value: s.audibilityKm,
            min: 3,
            max: 60,
            divisions: 57,
            valueLabel: '${s.audibilityKm.round()} км',
            onChanged: (v) =>
                context.read<SettingsController>().setAudibilityKm(v),
          ),
      ],
    );
  }
}

/// 🛰 Android background watcher: follows the phone's location and wakes you when a
/// target comes into your zone — with the app closed, the phone locked, after a reboot.
/// 🌙 «Фонова тривога» по моїх місцях (native PlacesWatchService): off until turned on.
class _PlacesAlarmToggle extends StatefulWidget {
  const _PlacesAlarmToggle();
  @override
  State<_PlacesAlarmToggle> createState() => _PlacesAlarmToggleState();
}

class _PlacesAlarmToggleState extends State<_PlacesAlarmToggle> {
  BgStatus _st = const BgStatus();
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  Future<void> _refresh() async {
    final s = await NativeBridge.status();
    if (mounted) setState(() => _st = s);
  }

  Future<void> _toggle(bool v) async {
    if (_busy) return;
    setState(() => _busy = true);
    final settings = context.read<SettingsController>();
    final sync = context.read<NativeSync>();
    final messenger = ScaffoldMessenger.of(context);
    if (v) {
      final ps = sync.places();
      if (ps.isEmpty) {
        messenger.showSnackBar(const SnackBar(content: Text('Спершу додай місце в «Мої місця» й увімкни на ньому 🔔')));
        setState(() => _busy = false);
        return;
      }
      await NativeBridge.enable(
          places: ps, radiusKm: settings.alarmRadiusKm, mode: settings.placesAlarmMode, official: settings.placesAlarmOfficial);
      settings.setPlacesAlarm(true);
      await Future<void>.delayed(const Duration(milliseconds: 800));
      final st = await NativeBridge.status();
      if (mounted && !st.battery) {
        final go = await showDialog<bool>(
          context: context,
          builder: (c) => AlertDialog(
            title: const Text('Щоб будило вночі'),
            content: const Text('Вимкни для WarAlarm «оптимізацію батареї» — інакше телефон може приспати фонову тривогу. У списку, що відкриється, обери «Усі застосунки» → WarAlarm → «Не оптимізувати».'),
            actions: [
              TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Пізніше')),
              FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Відкрити')),
            ],
          ),
        );
        if (go == true) await NativeBridge.openBatterySettings();
      }
      messenger.showSnackBar(SnackBar(
        content: Text('🌙 Фонова тривога увімкнена: ${ps.length == 1 ? ps.first.name : '${ps.length} місць'} · '
            'зона ${settings.alarmRadiusKm.round()} км'),
      ));
    } else {
      await NativeBridge.disable();
      settings.setPlacesAlarm(false);
      messenger.showSnackBar(const SnackBar(content: Text('Фонову тривогу вимкнено')));
    }
    await _refresh();
    if (mounted) setState(() => _busy = false);
  }

  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    final status = !s.placesAlarm
        ? 'Застосунок сам стежитиме за твоїми місцями (з 🔔) навіть закритим і вночі: ціль ближче '
            '${s.alarmRadiusKm.round()} км чи загроза балістики — сирена, доки не торкнешся, або лише коротка '
            'вібрація (~5 с, без жодного звуку). Сповіщення — від самого WarAlarm, ntfy не потрібен.'
        : [
            _st.running ? '🟢 Працює' : '⏸ Не працює — торкнись перемикача ще раз',
            if (!_st.notify) '🔕 сповіщення заборонені — дозволь у налаштуваннях телефону',
            if (!_st.battery) '🔋 оптимізація батареї увімкнена',
          ].join(' · ');
    return Column(children: [
      _ToggleRow(
        icon: Icons.notifications_active_rounded,
        title: 'Фонова тривога по моїх місцях',
        subtitle: 'Будить уночі, навіть коли застосунок закритий',
        value: s.placesAlarm,
        onChanged: _busy ? (_) {} : _toggle,
        accent: AppColors.threat,
      ),
      Padding(
        padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
        child: Text(status, style: TextStyle(fontSize: 12, color: AppColors.textMuted)),
      ),
      if (s.placesAlarm) ...[
        const _BgModeSelector(),
        _ToggleRow(
          icon: Icons.campaign_rounded,
          title: 'Офіційна тривога й відбій',
          subtitle: 'Звичайне сповіщення, коли в районі місця оголосили / зняли тривогу',
          value: s.placesAlarmOfficial,
          onChanged: s.setPlacesAlarmOfficial,
          accent: AppColors.primary,
        ),
        if (!_st.battery)
          Align(
            alignment: Alignment.centerLeft,
            child: Padding(
              padding: const EdgeInsets.fromLTRB(8, 0, 16, 8),
              child: TextButton.icon(
                onPressed: () async {
                  await NativeBridge.openBatterySettings();
                  await _refresh();
                },
                icon: const Icon(Icons.battery_alert_rounded, size: 18),
                label: const Text('Вимкнути оптимізацію батареї'),
              ),
            ),
          ),
      ],
    ]);
  }
}

/// Як подає тривогу фонова служба (🌙 місця й 🛰 геопозиція — спільно): сирена, доки не торкнешся,
/// або коротка вібрація ~5 с без звуку. Поки застосунок згорнутий, його власна сирена мовчить.
class _BgModeSelector extends StatelessWidget {
  const _BgModeSelector();

  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 0, 16, 6),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        SegmentedButton<String>(
          segments: const [
            ButtonSegment(value: 'sound', icon: Icon(Icons.volume_up_rounded), label: Text('Звук і вібрація')),
            ButtonSegment(value: 'vibrate', icon: Icon(Icons.vibration_rounded), label: Text('Лише вібрація')),
          ],
          selected: {s.placesAlarmMode},
          onSelectionChanged: (v) => s.setPlacesAlarmMode(v.first),
        ),
        Padding(
          padding: const EdgeInsets.only(top: 4),
          child: Text(
            s.placesAlarmMode == 'vibrate'
                ? 'У фоні: вібрація ~5 с, без жодного звуку — і для тривоги, і для відбою.'
                : 'У фоні: сирена й вібрація, доки не торкнешся сповіщення.',
            style: TextStyle(fontSize: 12, color: AppColors.textMuted),
          ),
        ),
      ]),
    );
  }
}

/// Native GeoWatchService (Kotlin); here only the switch, permissions and its status.
class _BackgroundAlarmToggle extends StatefulWidget {
  const _BackgroundAlarmToggle();
  @override
  State<_BackgroundAlarmToggle> createState() => _BackgroundAlarmToggleState();
}

class _BackgroundAlarmToggleState extends State<_BackgroundAlarmToggle> {
  bool _busy = false;
  GeoWatchStatus _st = const GeoWatchStatus();

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  Future<void> _refresh() async {
    final s = await BackgroundAlarm.status();
    if (mounted) setState(() => _st = s);
  }

  /// The fallback point when the phone has no fix: the first place whose bell is on.
  MonitoredPlace? _homePlace() {
    final ps = context.read<MapDataController>().alarmPlaces.where((p) => p.id != 'here');
    return ps.isEmpty ? null : ps.first;
  }

  Future<bool> _ask(String title, String text, String yes) async =>
      await showDialog<bool>(
        context: context,
        builder: (c) => AlertDialog(
          title: Text(title),
          content: Text(text),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Пізніше')),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(yes)),
          ],
        ),
      ) ==
      true;

  Future<void> _toggle(bool v) async {
    if (_busy) return;
    setState(() => _busy = true);
    final settings = context.read<SettingsController>();
    final messenger = ScaffoldMessenger.of(context);
    if (v) {
      final home = _homePlace();
      final ok = await BackgroundAlarm.enable(
        radiusKm: settings.alarmRadiusKm,
        homeLat: home?.lat,
        homeLon: home?.lon,
        homeName: home?.name,
      );
      settings.setBackgroundAlarm(ok);
      if (!ok) {
        messenger.showSnackBar(const SnackBar(
          content: Text('Без дозволу на геопозицію стежити не вийде — дозволь його в налаштуваннях телефону.'),
          duration: Duration(seconds: 6),
        ));
      } else {
        var st = await BackgroundAlarm.status();
        if (mounted && !st.background &&
            await _ask('Дозволити «завжди»?',
                'Щоб WarAlarm сам вмикався після перезавантаження телефону, у наступному вікні обери '
                    '«Дозволити завжди» (Allow all the time). Без цього після перезавантаження '
                    'треба буде один раз торкнутися сповіщення.',
                'Далі')) {
          st = await BackgroundAlarm.requestBackground();
        }
        if (mounted && !st.battery &&
            await _ask('Щоб будило вночі',
                'Вимкни для WarAlarm «оптимізацію батареї» — інакше телефон може приспати стеження. У списку обери «Усі застосунки» → WarAlarm → «Не оптимізувати».',
                'Відкрити')) {
          await BackgroundAlarm.openBatterySettings();
        }
        messenger.showSnackBar(const SnackBar(
          content: Text('🛰 Стежу за тобою: тривога, щойно ціль підійде до того місця, де ти зараз.'),
          duration: Duration(seconds: 5),
        ));
      }
    } else {
      await BackgroundAlarm.disable();
      settings.setBackgroundAlarm(false);
      if (mounted) context.read<MapDataController>().setHere(null, null, 0);
      messenger.showSnackBar(const SnackBar(content: Text('Фонове стеження вимкнено')));
    }
    await _refresh();
    if (mounted) setState(() => _busy = false);
  }

  String _statusLine(SettingsController s) {
    if (!s.backgroundAlarm) {
      return 'Телефон сам стежитиме, де ти, і розбудить, коли ціль підлетить ближче '
          '${s.alarmRadiusKm.round()} км — навіть коли застосунок закритий, а телефон заблоковано. '
          'Потрібен дозвіл на геопозицію.';
    }
    final parts = <String>[
      _st.running ? '🟢 Працює' : '⏸ Не працює — торкнись перемикача ще раз',
      if (_st.hasFreshFix)
        '📍 геопозиція о ${TimeOfDay.fromDateTime(DateTime.fromMillisecondsSinceEpoch(_st.at)).format(context)}'
      else
        '📍 чекаю на геопозицію',
      if (!_st.background) '⚠ після перезавантаження — торкнись сповіщення',
      if (!_st.battery) '🔋 оптимізація батареї увімкнена',
    ];
    return parts.join(' · ');
  }

  @override
  Widget build(BuildContext context) {
    final s = context.watch<SettingsController>();
    return Column(
      children: [
        _ToggleRow(
          icon: Icons.my_location_rounded,
          title: 'Стежити за мною у фоні',
          subtitle: 'Тривоги там, де ти зараз — навіть із закритим застосунком',
          value: s.backgroundAlarm,
          onChanged: _busy ? (_) {} : _toggle,
          accent: AppColors.threat,
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 0, 16, 6),
          child: Text(_statusLine(s), style: TextStyle(fontSize: 12, color: AppColors.textMuted)),
        ),
        // Режим спільний з «Фоновою тривогою по моїх місцях» — там він уже показаний.
        if (s.backgroundAlarm && !s.placesAlarm) const _BgModeSelector(),
        if (s.backgroundAlarm && !_st.battery)
          Align(
            alignment: Alignment.centerLeft,
            child: Padding(
              padding: const EdgeInsets.fromLTRB(8, 0, 16, 8),
              child: TextButton.icon(
                onPressed: () async {
                  await BackgroundAlarm.openBatterySettings();
                  await _refresh();
                },
                icon: const Icon(Icons.battery_alert_rounded, size: 18),
                label: const Text('Вимкнути оптимізацію батареї'),
              ),
            ),
          ),
      ],
    );
  }
}

class _TestSirenButton extends StatelessWidget {
  const _TestSirenButton();

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 6, 16, 10),
      child: SizedBox(
        width: double.infinity,
        child: OutlinedButton.icon(
          onPressed: () {
            context.read<AlarmController>().testSiren();
            ScaffoldMessenger.of(context).showSnackBar(
              const SnackBar(
                content: Text('Тест сирени · 5 секунд'),
                duration: Duration(seconds: 5),
              ),
            );
          },
          icon: Icon(Icons.campaign_rounded, color: AppColors.threat),
          label: const Text('Перевірити сирену',
              style: TextStyle(fontWeight: FontWeight.w700)),
          style: OutlinedButton.styleFrom(
            foregroundColor: AppColors.threatDark,
            backgroundColor: AppColors.threat.withValues(alpha: AppColors.isDark ? 0.12 : 0.08),
            side: BorderSide(color: AppColors.threat.withValues(alpha: 0.55)),
            padding: const EdgeInsets.symmetric(vertical: 14),
          ),
        ),
      ),
    );
  }
}

class _Group extends StatelessWidget {
  const _Group({required this.title, required this.children});
  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        SectionLabel(title),
        GlassContainer(
          padding: const EdgeInsets.fromLTRB(4, 6, 4, 6),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              for (var i = 0; i < children.length; i++) ...[
                if (i > 0) Divider(height: 1, indent: 66, endIndent: 12, color: AppColors.divider),
                children[i],
              ],
            ],
          ),
        ),
      ],
    );
  }
}

class _ToggleRow extends StatelessWidget {
  const _ToggleRow({
    required this.icon,
    required this.title,
    required this.subtitle,
    required this.value,
    required this.onChanged,
    this.accent,
  });

  final IconData icon;
  final String title;
  final String subtitle;
  final bool value;
  final ValueChanged<bool> onChanged;
  final Color? accent;

  @override
  Widget build(BuildContext context) {
    final accent = this.accent ?? AppColors.primary;
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
      child: Row(
        children: [
          IconTile(icon, color: accent, size: 40),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(title,
                    style: TextStyle(
                        fontSize: 14.5,
                        fontWeight: FontWeight.w600,
                        color: AppColors.textPrimary)),
                Text(subtitle,
                    style: TextStyle(
                        fontSize: 12.5, color: AppColors.textSecondary)),
              ],
            ),
          ),
          Switch(
            value: value,
            onChanged: onChanged,
            activeTrackColor: accent,
            activeThumbColor: Colors.white,
          ),
        ],
      ),
    );
  }
}

class _NameField extends StatefulWidget {
  const _NameField({required this.value, required this.onChanged});
  final String value;
  final ValueChanged<String> onChanged;

  @override
  State<_NameField> createState() => _NameFieldState();
}

class _NameFieldState extends State<_NameField> {
  late final TextEditingController _ctl =
      TextEditingController(text: widget.value);

  @override
  void dispose() {
    _ctl.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      child: Row(
        children: [
          IconTile(Icons.person_rounded, color: AppColors.primary, size: 40),
          const SizedBox(width: 14),
          Expanded(
            child: TextField(
              controller: _ctl,
              onSubmitted: widget.onChanged,
              onTapOutside: (_) => widget.onChanged(_ctl.text),
              decoration: const InputDecoration(
                labelText: 'Імʼя в чаті',
                hintText: 'Гість',
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class _AiKeyField extends StatefulWidget {
  const _AiKeyField({required this.value, required this.onChanged});
  final String value;
  final ValueChanged<String> onChanged;

  @override
  State<_AiKeyField> createState() => _AiKeyFieldState();
}

class _AiKeyFieldState extends State<_AiKeyField> {
  late final TextEditingController _ctl =
      TextEditingController(text: widget.value);
  bool _obscure = true;

  @override
  void dispose() {
    _ctl.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 8, 16, 4),
      child: TextField(
        controller: _ctl,
        obscureText: _obscure,
        onChanged: widget.onChanged,
        decoration: InputDecoration(
          labelText: 'API-ключ ШІ',
          hintText: 'sk-ant-…  /  AIza…',
          prefixIcon: const Icon(Icons.key_rounded, size: 20),
          suffixIcon: IconButton(
            icon: Icon(_obscure ? Icons.visibility_rounded : Icons.visibility_off_rounded,
                size: 20),
            onPressed: () => setState(() => _obscure = !_obscure),
          ),
        ),
      ),
    );
  }
}

class _AiModelField extends StatefulWidget {
  const _AiModelField({
    required this.value,
    required this.apiKey,
    required this.onChanged,
  });
  final String value;
  final String apiKey;
  final ValueChanged<String> onChanged;

  @override
  State<_AiModelField> createState() => _AiModelFieldState();
}

class _AiModelFieldState extends State<_AiModelField> {
  late final TextEditingController _ctl =
      TextEditingController(text: widget.value);

  @override
  void dispose() {
    _ctl.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final hint = widget.apiKey.trim().isEmpty
        ? 'claude-haiku-4-5 / gemini-2.5-flash'
        : AiService.defaultModel(widget.apiKey);
    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 4, 16, 4),
      child: TextField(
        controller: _ctl,
        onChanged: widget.onChanged,
        decoration: InputDecoration(
          labelText: 'Модель (необовʼязково)',
          hintText: hint,
          prefixIcon: const Icon(Icons.memory_rounded, size: 20),
        ),
      ),
    );
  }
}

class _InfoRow extends StatelessWidget {
  const _InfoRow({required this.label, required this.value});
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
      child: Row(
        children: [
          Text(label,
              style: TextStyle(
                  fontSize: 13.5, color: AppColors.textSecondary)),
          const Spacer(),
          Flexible(
            child: Text(
              value,
              textAlign: TextAlign.right,
              style: TextStyle(
                  fontSize: 13.5,
                  fontWeight: FontWeight.w600,
                  color: AppColors.textPrimary),
            ),
          ),
        ],
      ),
    );
  }
}
