import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:provider/provider.dart';
import 'package:share_plus/share_plus.dart';

import '../controllers/area_log_controller.dart';
import '../controllers/map_data_controller.dart';
import '../data/oblast_lookup.dart';
import '../domain/area_history.dart' show fmtSpan;
import '../domain/period_summary.dart';
import '../theme/app_colors.dart';
import '../widgets/glass_container.dart';
import '../widgets/section_header.dart';
import '../widgets/ui_kit.dart';
import 'analytics_screen.dart' show ChartCard, KpiTile, ProgressLine;
import 'home_shell.dart' show PageBody;

String _two(int v) => v.toString().padLeft(2, '0');
String _hm(DateTime t) => '${_two(t.hour)}:${_two(t.minute)}';
String _dm(DateTime t) => '${t.day}.${_two(t.month)}';
String _dmhm(DateTime t) => '${_dm(t)} ${_hm(t)}';
String _hours(int m) => fmtSpan(Duration(minutes: m));

/// Ніч, як у нічному зведенні бота: 18:00 учора → 08:00 сьогодні (або «досі», якщо ще ніч).
(DateTime, DateTime) nightWindow(DateTime now) {
  final from = DateTime(now.year, now.month, now.day - 1, 18);
  return now.hour < 8 ? (from, now) : (from, DateTime(now.year, now.month, now.day, 8));
}

/// 📊 Підсумки за період: ніч, доба, тиждень чи свій проміжок — тривоги по областях,
/// пік, сповіщення громад, вибухи, мапа, мої місця й текст для поширення.
class SummaryScreen extends StatefulWidget {
  const SummaryScreen({super.key});

  @override
  State<SummaryScreen> createState() => _SummaryScreenState();
}

class _SummaryScreenState extends State<SummaryScreen> {
  String _preset = 'night';
  DateTime? _cFrom, _cTo;
  Map<String, Map<dynamic, dynamic>>? _all;
  bool _loading = false, _failed = false;
  String? _memoKey;
  PeriodSummary? _memo;

  static const _presets = [('night', 'Ніч'), ('day', 'Доба'), ('3d', '3 дні'), ('week', 'Тиждень'), ('custom', 'Свій…')];

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load({bool force = false}) async {
    setState(() => _loading = true);
    final v = await context.read<AreaLogController>().allOblasts(force: force);
    if (!mounted) return;
    setState(() {
      _loading = false;
      _failed = v == null;
      if (v != null) {
        _all = v;
        _memoKey = null;
      }
    });
  }

  (DateTime, DateTime) _window(DateTime now) => switch (_preset) {
        'day' => (now.subtract(const Duration(hours: 24)), now),
        '3d' => (now.subtract(const Duration(days: 3)), now),
        'week' => (now.subtract(const Duration(days: 7)), now),
        'custom' when _cFrom != null && _cTo != null => (_cFrom!, _cTo!),
        _ => nightWindow(now),
      };

  String _label(DateTime f, DateTime t, DateTime now) {
    final toNow = now.difference(t).inMinutes.abs() < 2;
    return '${_dmhm(f)} – ${toNow ? 'зараз' : (f.day == t.day && f.month == t.month ? _hm(t) : _dmhm(t))}';
  }

  @override
  Widget build(BuildContext context) {
    final data = context.watch<MapDataController>();
    final now = DateTime.now();
    final (from, to) = _window(now);
    final label = _label(from, to, now);
    final all = _all;
    PeriodSummary? s;
    if (all != null) {
      // Перераховуємо раз на хвилину (екран перебудовується частіше).
      final key = '$_preset|${from.millisecondsSinceEpoch ~/ 60000}|${to.millisecondsSinceEpoch ~/ 60000}|'
          '${data.places.map((p) => '${p.lat},${p.lon}').join(';')}|${identityHashCode(all)}';
      if (key != _memoKey) {
        _memo = PeriodSummary.compute(all, from, to, places: data.places, now: now);
        _memoKey = key;
      }
      s = _memo;
    }

    return PageBody(
      child: LayoutBuilder(builder: (context, c) {
        final wide = c.maxWidth >= 900;
        return Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            SectionHeader(
              title: 'Підсумки',
              subtitle: '$label · ${_hours(to.difference(from).inMinutes)}',
              icon: Icons.summarize_rounded,
              iconColor: AppColors.night,
              trailing: s == null || s.empty
                  ? null
                  : IconButton(
                      tooltip: 'Поділитися',
                      icon: Icon(Icons.ios_share_rounded, color: AppColors.textSecondary),
                      onPressed: () => Share.share(s!.shareText(label)),
                    ),
            ),
            const SizedBox(height: 14),
            SingleChildScrollView(
              scrollDirection: Axis.horizontal,
              child: Segmented<String>(
                value: _preset,
                items: _presets,
                onChanged: (p) async {
                  if (p == 'custom') {
                    final ok = await _pickCustom(context, from, to);
                    if (!ok) return;
                  }
                  setState(() => _preset = p);
                },
              ),
            ),
            if (_preset == 'custom' && _cFrom != null) ...[
              const SizedBox(height: 8),
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton.icon(
                  onPressed: () async {
                    if (await _pickCustom(context, from, to)) setState(() {});
                  },
                  icon: const Icon(Icons.edit_calendar_rounded, size: 18),
                  label: Text('Змінити період: $label'),
                ),
              ),
            ],
            const SizedBox(height: 16),
            if (s == null)
              _state()
            else ...[
              if (_preset == 'night' && data.hasNight) ...[_botNight(data), const SizedBox(height: 16)],
              _kpis(s, c.maxWidth),
              const SizedBox(height: 16),
              _row(wide, [(3, _mapCard(s)), (2, _oblastsCard(s))]),
              const SizedBox(height: 16),
              _timeline(s),
              const SizedBox(height: 16),
              _row(wide, [(1, _notesCard(s)), (1, _impactsCard(s))]),
              if (s.places.isNotEmpty) ...[const SizedBox(height: 16), _placesCard(s)],
              const SizedBox(height: 16),
              _textCard(s, label),
              const SizedBox(height: 8),
              Text(
                'Джерело: офіційні тривоги районів і сповіщення громад (UkraineAlarm), історія — до 60 днів.',
                style: TextStyle(fontSize: 11.5, color: AppColors.textMuted),
              ),
            ],
          ],
        );
      }),
    );
  }

  Widget _state() {
    if (_loading || (!_failed && _all == null)) {
      return const Padding(
        padding: EdgeInsets.all(40),
        child: Center(child: CircularProgressIndicator(strokeWidth: 2)),
      );
    }
    return GlassContainer(
      child: Column(children: [
        Text('Не вдалося завантажити історію тривог.', style: TextStyle(color: AppColors.textSecondary)),
        const SizedBox(height: 10),
        FilledButton.tonal(onPressed: () => _load(force: true), child: const Text('Спробувати ще')),
      ]),
    );
  }

  Widget _row(bool wide, List<(int, Widget)> items) {
    if (!wide) {
      return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        for (var i = 0; i < items.length; i++) ...[if (i > 0) const SizedBox(height: 16), items[i].$2],
      ]);
    }
    return IntrinsicHeight(
      child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        for (var i = 0; i < items.length; i++) ...[
          if (i > 0) const SizedBox(width: 16),
          Expanded(flex: items[i].$1, child: items[i].$2),
        ],
      ]),
    );
  }

  /// Зведення бота за ніч (пуски, ракети, хвилі) — коли є.
  Widget _botNight(MapDataController data) => Notice(
        color: AppColors.night,
        emoji: '🌙',
        title: 'Зведення бота за ніч · ${data.nightPeriod}',
        lines: [
          if (data.nightLaunched > 0) 'Запущено ~${data.nightLaunched} (хвиль: ${data.nightWaves})',
          if (data.nightMaxAir > 0) 'Максимум у повітрі ~${data.nightMaxAir}',
          if (data.nightCruiseAt.isNotEmpty || data.nightMissiles > 0)
            'Крилаті ракети${data.nightMissiles > 0 ? ' (за ПС ЗСУ: ${data.nightMissiles})' : ''}'
                '${data.nightCruiseAt.isNotEmpty ? ' — на ${data.nightCruiseAt}' : ''}',
          if (data.nightHyper > 0) 'Циркони: ~${data.nightHyper}',
          if (data.nightBallistic > 0) 'Балістика: ${data.nightBallistic}',
          if (data.nightKab > 0) 'КАБ: ~${data.nightKab}',
          if (data.nightTop.isNotEmpty) 'Найбільше: ${data.nightTop}',
          if (data.nightImpacts > 0) 'Вибухи: ${data.nightImpacts} — ${data.nightImpactAt}',
        ],
      );

  Widget _kpis(PeriodSummary s, double w) {
    final real = s.oblasts.where((o) => o.oblast != 'Kiev City').toList();
    final tiles = [
      KpiTile(
        icon: Icons.warning_amber_rounded,
        color: AppColors.threat,
        label: 'Області з тривогою',
        value: '${real.length}',
        unit: 'з 24',
        note: real.isEmpty ? 'тривог не було' : 'найдовше: ${oblastShort(real.first.oblast)}',
      ),
      KpiTile(
        icon: Icons.campaign_outlined,
        color: AppColors.warn,
        label: 'Районних тривог',
        value: '${s.raionAlarms}',
        note: 'почались за період',
      ),
      KpiTile(
        icon: Icons.stacked_line_chart_rounded,
        color: AppColors.night,
        label: 'Пік одночасно',
        value: '${s.peakOblasts}',
        unit: 'обл.',
        note: s.peakAt == null ? '—' : 'о ${_hm(s.peakAt!)}${s.peakAt!.day != s.to.day ? ' (${_dm(s.peakAt!)})' : ''}',
      ),
      KpiTile(
        icon: Icons.local_fire_department_outlined,
        color: const Color(0xFFFF8A1C),
        label: 'Вибухи',
        value: '${s.count('impact')}',
        note: s.topPlaces('impact', 2).map((p) => p.$1).join(', ').isEmpty
            ? 'не повідомляли'
            : s.topPlaces('impact', 2).map((p) => p.$1).join(', '),
      ),
    ];
    final cols = w >= 900 ? 4 : 2;
    return Column(children: [
      for (var i = 0; i < tiles.length; i += cols)
        Padding(
          padding: EdgeInsets.only(bottom: i + cols < tiles.length ? 12 : 0),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            for (var j = i; j < i + cols; j++) ...[
              if (j > i) const SizedBox(width: 12),
              Expanded(child: j < tiles.length ? tiles[j] : const SizedBox()),
            ],
          ]),
        ),
    ]);
  }

  Widget _mapCard(PeriodSummary s) {
    Widget dot(Color c, String t, {double r = 5}) => Row(mainAxisSize: MainAxisSize.min, children: [
          Container(width: r * 2, height: r * 2, decoration: BoxDecoration(color: c, shape: BoxShape.circle)),
          const SizedBox(width: 5),
          Text(t, style: TextStyle(fontSize: 11.5, color: AppColors.textSecondary)),
        ]);
    return ChartCard(
      title: 'Мапа періоду',
      subtitle: 'Насиченіше — довше тривога · точки — сповіщення громад',
      icon: Icons.map_outlined,
      accent: AppColors.night,
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        AspectRatio(
          aspectRatio: 1.45,
          child: CustomPaint(painter: _SummaryMapPainter(s, AppColors.isDark)),
        ),
        const SizedBox(height: 10),
        Wrap(spacing: 14, runSpacing: 6, children: [
          dot(const Color(0xFFFFD54A), 'БпЛА', r: 3),
          dot(const Color(0xFFC77DFF), 'КАБ', r: 4),
          dot(const Color(0xFFFF3B30), 'балістика', r: 4.5),
          dot(const Color(0xFFFF8A1C), 'вибух'),
        ]),
      ]),
    );
  }

  Widget _oblastsCard(PeriodSummary s) {
    final l = s.oblasts.where((o) => o.minutes > 0).take(10).toList();
    final max = l.isEmpty ? 1 : l.first.minutes;
    return ChartCard(
      title: 'Найдовше під тривогою',
      subtitle: 'Час тривоги хоч у частині області',
      icon: Icons.timer_outlined,
      accent: AppColors.threat,
      child: l.isEmpty
          ? Text('Тривог не було 🟢', style: TextStyle(color: AppColors.textSecondary))
          : Column(children: [
              for (final o in l)
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                    Row(children: [
                      Expanded(
                        child: Text(oblastShort(o.oblast),
                            style: TextStyle(fontSize: 13.5, fontWeight: FontWeight.w700, color: AppColors.textPrimary)),
                      ),
                      if (o.alarms > 0)
                        Text('${o.alarms} трив. · ', style: TextStyle(fontSize: 12, color: AppColors.textMuted)),
                      Text(_hours(o.minutes),
                          style: TextStyle(fontSize: 13, fontWeight: FontWeight.w800, color: AppColors.textSecondary)),
                    ]),
                    const SizedBox(height: 5),
                    ProgressLine(o.minutes / max,
                        color: o.redMinutes >= o.minutes * 0.5 ? const Color(0xFFC8392F) : const Color(0xFFCCA116)),
                  ]),
                ),
            ]),
    );
  }

  Widget _timeline(PeriodSummary s) {
    final n = s.oblastsByHour.length;
    final step = n == 0 ? 60 : (s.periodMinutes / n).round();
    final hi = math.max(1, s.oblastsByHour.fold<int>(0, math.max));
    return ChartCard(
      title: 'Тривоги в часі',
      subtitle: 'Скільки областей під тривогою · ${step >= 300 ? 'кожні 6 год' : 'щогодини'} · червоним — червона тривога',
      icon: Icons.bar_chart_rounded,
      accent: AppColors.warn,
      child: SizedBox(
        height: 150,
        child: LayoutBuilder(builder: (context, c) {
          final bw = n == 0 ? 0.0 : c.maxWidth / n;
          final labelEvery = math.max(1, (n / 8).ceil());
          return Stack(children: [
            for (var i = 0; i < n; i++) ...[
              Positioned(
                left: i * bw + bw * 0.15,
                width: bw * 0.7,
                bottom: 20,
                height: (s.oblastsByHour[i] / hi) * 116,
                child: Container(
                  decoration: BoxDecoration(
                    color: const Color(0xFFCCA116).withValues(alpha: 0.85),
                    borderRadius: const BorderRadius.vertical(top: Radius.circular(3)),
                  ),
                ),
              ),
              Positioned(
                left: i * bw + bw * 0.15,
                width: bw * 0.7,
                bottom: 20,
                height: (s.redByHour[i] / hi) * 116,
                child: Container(
                  decoration: BoxDecoration(
                    color: const Color(0xFFC8392F),
                    borderRadius: const BorderRadius.vertical(top: Radius.circular(3)),
                  ),
                ),
              ),
              if (i % labelEvery == 0)
                Positioned(
                  left: i * bw,
                  bottom: 0,
                  child: Text(
                    () {
                      final t = s.from.add(Duration(minutes: i * step));
                      return step >= 300 || n > 30 ? '${_dm(t)} ${_two(t.hour)}' : _two(t.hour);
                    }(),
                    style: TextStyle(fontSize: 10.5, color: AppColors.textMuted),
                  ),
                ),
            ],
            Positioned(
              right: 0,
              top: 0,
              child: Text('макс. $hi обл.', style: TextStyle(fontSize: 11, color: AppColors.textMuted)),
            ),
          ]);
        }),
      ),
    );
  }

  Widget _notesCard(PeriodSummary s) {
    final kinds = [
      ('Drone', '🛸', 'БпЛА'),
      ('Kab', '💣', 'КАБ'),
      ('Ballistic', '☄', 'Балістика'),
      ('Missile', '🚀', 'Ракети'),
      ('Shelling', '💥', 'Обстріл'),
    ].where((k) => s.count(k.$1) > 0).toList();
    return ChartCard(
      title: 'Сповіщення громад',
      subtitle: 'Офіційні «загроза …» по громадах',
      icon: Icons.notifications_active_outlined,
      accent: AppColors.primary,
      child: kinds.isEmpty
          ? Text('Сповіщень не було', style: TextStyle(color: AppColors.textSecondary))
          : Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              for (final k in kinds) ...[
                Row(children: [
                  Text(k.$2, style: const TextStyle(fontSize: 18)),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(k.$3,
                        style: TextStyle(fontSize: 14, fontWeight: FontWeight.w700, color: AppColors.textPrimary)),
                  ),
                  Text('${s.count(k.$1)}',
                      style: TextStyle(fontSize: 16, fontWeight: FontWeight.w800, color: AppColors.textPrimary)),
                ]),
                Padding(
                  padding: const EdgeInsets.only(left: 30, top: 2, bottom: 10),
                  child: Text(
                    s.topPlaces(k.$1, 4).map((p) => p.$2 > 1 ? '${p.$1} ×${p.$2}' : p.$1).join(', '),
                    style: TextStyle(fontSize: 12, color: AppColors.textMuted),
                  ),
                ),
              ],
            ]),
    );
  }

  Widget _impactsCard(PeriodSummary s) {
    final l = s.notes.where((n) => n.kind == 'impact').toList().reversed.take(12).toList();
    return ChartCard(
      title: 'Вибухи',
      subtitle: 'Повідомлення громад про вибухи',
      icon: Icons.local_fire_department_outlined,
      accent: const Color(0xFFFF8A1C),
      child: l.isEmpty
          ? Text('Про вибухи не повідомляли', style: TextStyle(color: AppColors.textSecondary))
          : Column(children: [
              for (final n in l)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 4),
                  child: Row(children: [
                    SizedBox(
                      width: 78,
                      child: Text(s.periodMinutes > 24 * 60 ? _dmhm(n.at) : _hm(n.at),
                          style: TextStyle(fontSize: 12.5, color: AppColors.textMuted)),
                    ),
                    Expanded(
                      child: Text(n.place,
                          style: TextStyle(fontSize: 13.5, fontWeight: FontWeight.w600, color: AppColors.textPrimary)),
                    ),
                    Text(oblastShort(n.oblast), style: TextStyle(fontSize: 12, color: AppColors.textMuted)),
                  ]),
                ),
            ]),
    );
  }

  Widget _placesCard(PeriodSummary s) => ChartCard(
        title: 'Мої місця',
        subtitle: 'Тривоги в районах і громадах ваших місць',
        icon: Icons.place_outlined,
        accent: AppColors.safe,
        child: Column(children: [
          for (final p in s.places)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 6),
              child: Row(children: [
                Text(p.place.icon, style: const TextStyle(fontSize: 20)),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text(p.place.name,
                        style: TextStyle(fontSize: 14, fontWeight: FontWeight.w700, color: AppColors.textPrimary)),
                    Text(
                      p.alarms == 0
                          ? 'Тривог не було 🟢'
                          : '${p.alarms} тривог · разом ${_hours(p.minutes)}'
                              '${p.red > 0 ? ' (червона ${_hours(p.red)})' : ''}'
                              '${p.longestStart != null && p.alarms > 1 ? ' · найдовша з ${_hm(p.longestStart!)}, ${_hours(p.longest)}' : ''}',
                      style: TextStyle(fontSize: 12.5, color: AppColors.textSecondary),
                    ),
                  ]),
                ),
              ]),
            ),
        ]),
      );

  Widget _textCard(PeriodSummary s, String label) {
    final text = s.shareText(label);
    return ChartCard(
      title: 'Текст підсумку',
      subtitle: 'Для чату чи каналу',
      icon: Icons.notes_rounded,
      accent: AppColors.textSecondary,
      trailing: Row(mainAxisSize: MainAxisSize.min, children: [
        IconButton(
          tooltip: 'Копіювати',
          icon: Icon(Icons.copy_rounded, size: 20, color: AppColors.textSecondary),
          onPressed: () {
            Clipboard.setData(ClipboardData(text: text));
            ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('Скопійовано')));
          },
        ),
        IconButton(
          tooltip: 'Поділитися',
          icon: Icon(Icons.ios_share_rounded, size: 20, color: AppColors.textSecondary),
          onPressed: () => Share.share(text),
        ),
      ]),
      child: SelectableText(text, style: TextStyle(fontSize: 13.5, height: 1.45, color: AppColors.textPrimary)),
    );
  }

  /// Свій період: день і час початку й кінця (останні 60 днів).
  Future<bool> _pickCustom(BuildContext context, DateTime from, DateTime to) async {
    var f = _cFrom ?? from, t = _cTo ?? to;
    final now = DateTime.now();
    final days = [for (var i = 0; i < 60; i++) DateTime(now.year, now.month, now.day - i)];
    final times = [for (var m = 0; m < 24 * 60; m += 30) m];
    const wd = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'];
    String dayLabel(DateTime d) => i0(d, now) == 0 ? 'Сьогодні' : i0(d, now) == 1 ? 'Учора' : '${wd[d.weekday - 1]} ${_dm(d)}';

    final ok = await showModalBottomSheet<bool>(
      context: context,
      backgroundColor: AppColors.surface,
      isScrollControlled: true,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
      builder: (ctx) => StatefulBuilder(builder: (ctx, setS) {
        Widget row(String title, DateTime v, ValueChanged<DateTime> on) {
          final day = DateTime(v.year, v.month, v.day);
          final mins = v.hour * 60 + (v.minute >= 30 ? 30 : 0);
          return Row(children: [
            SizedBox(width: 64, child: Text(title, style: TextStyle(fontWeight: FontWeight.w700, color: AppColors.textPrimary))),
            Expanded(
              child: DropdownButton<DateTime>(
                isExpanded: true,
                value: days.firstWhere((d) => d == day, orElse: () => days.first),
                items: [for (final d in days) DropdownMenuItem(value: d, child: Text(dayLabel(d)))],
                onChanged: (d) => d == null ? null : on(d.add(Duration(minutes: mins))),
              ),
            ),
            const SizedBox(width: 12),
            DropdownButton<int>(
              value: mins,
              items: [for (final m in times) DropdownMenuItem(value: m, child: Text('${_two(m ~/ 60)}:${_two(m % 60)}'))],
              onChanged: (m) => m == null ? null : on(day.add(Duration(minutes: m))),
            ),
          ]);
        }

        final valid = t.isAfter(f);
        return SafeArea(
          child: Padding(
            padding: const EdgeInsets.fromLTRB(20, 16, 20, 16),
            child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Text('Свій період', style: TextStyle(fontSize: 19, fontWeight: FontWeight.w800, color: AppColors.textPrimary)),
              const SizedBox(height: 12),
              row('Від', f, (v) => setS(() => f = v)),
              row('До', t, (v) => setS(() => t = v)),
              const SizedBox(height: 6),
              Wrap(spacing: 8, children: [
                for (final (l, h) in [('Ніч 22–06', 22), ('Вечір 18–00', 18)])
                  ActionChip(
                    label: Text(l),
                    onPressed: () => setS(() {
                      final base = DateTime(f.year, f.month, f.day);
                      f = base.add(Duration(hours: h));
                      t = base.add(Duration(hours: h == 22 ? 32 : 24));
                      if (t.isAfter(now)) t = now;
                    }),
                  ),
              ]),
              if (!valid)
                Padding(
                  padding: const EdgeInsets.only(top: 8),
                  child: Text('Кінець має бути пізніше за початок', style: TextStyle(color: AppColors.threat)),
                ),
              const SizedBox(height: 14),
              FilledButton(
                onPressed: valid ? () => Navigator.pop(ctx, true) : null,
                child: const Text('Показати підсумки'),
              ),
            ]),
          ),
        );
      }),
    );
    if (ok == true) {
      _cFrom = f;
      _cTo = t.isAfter(now) ? now : t;
      return true;
    }
    return false;
  }

  static int i0(DateTime d, DateTime now) => DateTime(now.year, now.month, now.day).difference(d).inDays;
}

/// Мапа періоду: області — за тривалістю тривоги, поверх — сповіщення громад і вибухи.
class _SummaryMapPainter extends CustomPainter {
  _SummaryMapPainter(this.s, this.dark);
  final PeriodSummary s;
  final bool dark;

  static const _lon0 = 22.1, _lon1 = 40.3, _lat0 = 44.3, _lat1 = 52.4;

  @override
  void paint(Canvas canvas, Size size) {
    final k = math.cos(48.4 * math.pi / 180);
    final wDeg = (_lon1 - _lon0) * k, hDeg = _lat1 - _lat0;
    final scale = math.min(size.width / wDeg, size.height / hDeg);
    final ox = (size.width - wDeg * scale) / 2, oy = (size.height - hDeg * scale) / 2;
    Offset p(double lon, double lat) => Offset(ox + (lon - _lon0) * k * scale, oy + (_lat1 - lat) * scale);

    final mins = {for (final o in s.oblasts) o.oblast: o};
    final total = math.max(1, s.periodMinutes);
    final land = dark ? const Color(0xFF1C2330) : const Color(0xFFE3E8EF);
    final edge = Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 0.8
      ..color = (dark ? const Color(0xFF7D9BC9) : const Color(0xFF5A6B85)).withValues(alpha: 0.55);
    for (final (name, rings) in OblastLookup.instance.shapes) {
      final path = Path()..fillType = PathFillType.evenOdd;
      for (final r in rings) {
        path.moveTo(p(r[0][0], r[0][1]).dx, p(r[0][0], r[0][1]).dy);
        for (var i = 1; i < r.length; i++) {
          final q = p(r[i][0], r[i][1]);
          path.lineTo(q.dx, q.dy);
        }
        path.close();
      }
      final st = mins[name];
      var fill = land;
      if (st != null && st.minutes > 0) {
        final share = (st.minutes / total).clamp(0.0, 1.0);
        final base = st.redMinutes >= st.minutes * 0.5 ? const Color(0xFFC8392F) : const Color(0xFFCCA116);
        fill = Color.lerp(land, base, 0.25 + 0.7 * share)!;
      }
      canvas.drawPath(path, Paint()..color = fill);
      canvas.drawPath(path, edge);
    }

    const order = ['Drone', 'Kab', 'Ballistic', 'Missile', 'impact'];
    for (final kind in order) {
      final (c, r) = switch (kind) {
        'Drone' => (const Color(0xFFFFD54A), 1.8),
        'Kab' => (const Color(0xFFC77DFF), 2.6),
        'Ballistic' || 'Missile' => (const Color(0xFFFF3B30), 3.0),
        _ => (const Color(0xFFFF8A1C), 3.6),
      };
      final paint = Paint()..color = c.withValues(alpha: kind == 'Drone' ? 0.55 : 0.9);
      for (final n in s.notes.where((n) => n.kind == kind)) {
        final q = p(n.lon, n.lat);
        if (kind == 'impact') {
          canvas.drawCircle(q, r + 3, Paint()..color = c.withValues(alpha: 0.25));
        }
        canvas.drawCircle(q, r, paint);
      }
    }
  }

  @override
  bool shouldRepaint(covariant _SummaryMapPainter old) => old.s != s || old.dark != dark;
}
