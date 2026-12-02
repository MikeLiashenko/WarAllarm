import 'package:flutter/material.dart';
import 'package:provider/provider.dart';

import '../controllers/alerts_controller.dart';
import '../controllers/area_log_controller.dart';
import '../controllers/map_data_controller.dart';
import '../data/oblast_lookup.dart';
import '../domain/area_history.dart';
import '../theme/app_colors.dart';

const _days = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'];

String _two(int v) => v.toString().padLeft(2, '0');
String _hm(DateTime t) => '${_two(t.hour)}:${_two(t.minute)}';

/// 📍 Tap on a raion: is there an alarm now and for how long, plus its last 15 alarms.
Future<void> showRaionHistory(BuildContext context, String raion, double lat, double lon) {
  return showModalBottomSheet<void>(
    context: context,
    isScrollControlled: true,
    backgroundColor: AppColors.surface,
    shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(22))),
    builder: (_) => _RaionHistory(raion: raion, lat: lat, lon: lon),
  );
}

class _RaionHistory extends StatefulWidget {
  const _RaionHistory({required this.raion, required this.lat, required this.lon});
  final String raion;
  final double lat, lon;

  @override
  State<_RaionHistory> createState() => _RaionHistoryState();
}

class _RaionHistoryState extends State<_RaionHistory> {
  List<RaionAlarm>? _list;
  bool _failed = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final obl = OblastLookup.instance.nameAt(widget.lat, widget.lon);
    if (obl == null) {
      setState(() => _list = const []);
      return;
    }
    final node = await context.read<AreaLogController>().oblastNode(obl);
    if (!mounted) return;
    setState(() {
      _failed = node == null;
      _list = raionAlarms(node, widget.raion);
    });
  }

  String _norm(String s) => s.replaceAll('’', "'").replaceAll('ʼ', "'").toLowerCase();

  @override
  Widget build(BuildContext context) {
    final alerts = context.watch<AlertsController>();
    final data = context.watch<MapDataController>();
    final now = DateTime.now();
    final key = _norm(widget.raion);
    final obl = OblastLookup.instance.nameAt(widget.lat, widget.lon);
    String? level;
    for (final e in alerts.raions.entries) {
      if (_norm(e.key) == key) level = e.value;
    }
    level ??= obl == null ? null : alerts.oblastWhole[obl];
    int? since;
    for (final e in data.raionSince.entries) {
      if (_norm(e.key) == key) since = e.value;
    }
    since ??= obl == null ? null : data.oblastSince[obl];
    final list = _list;
    final ongoing = list?.where((a) => a.end == null).firstOrNull;
    final start = since != null ? DateTime.fromMillisecondsSinceEpoch(since) : ongoing?.start;
    final red = level == 'red';
    final week = list?.where((a) => now.difference(a.start).inDays < 7).toList() ?? const <RaionAlarm>[];
    final weekTotal = week.fold<Duration>(Duration.zero, (s, a) => s + a.lasted(now));

    return SafeArea(
      child: ConstrainedBox(
        constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * 0.8),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(20, 12, 20, 12),
          child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            Center(
              child: Container(
                width: 40,
                height: 4,
                decoration: BoxDecoration(color: AppColors.border, borderRadius: BorderRadius.circular(2)),
              ),
            ),
            const SizedBox(height: 12),
            Text('📍 ${widget.raion}',
                style: TextStyle(fontSize: 19, fontWeight: FontWeight.w800, color: AppColors.textPrimary)),
            const SizedBox(height: 10),
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(
                color: (level == null ? AppColors.safe : red ? AppColors.threat : AppColors.warn).withValues(alpha: 0.14),
                borderRadius: BorderRadius.circular(14),
              ),
              child: Row(children: [
                Text(level == null ? '🟢' : red ? '🔴' : '🟡', style: const TextStyle(fontSize: 22)),
                const SizedBox(width: 10),
                Expanded(
                  child: Text(
                    level == null
                        ? (list != null && list.isNotEmpty && list.first.end != null
                            ? 'Зараз без тривоги · відбій ${fmtSpan(now.difference(list.first.end!))} тому'
                            : 'Зараз без тривоги')
                        : '${red ? 'Повітряна тривога' : 'Жовтий рівень'}'
                            '${start != null ? ' · триває ${fmtSpan(now.difference(start))} (з ${now.difference(start).inHours < 20 ? _hm(start) : '${_two(start.day)}.${_two(start.month)}.${start.year}'})' : ''}',
                    style: TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, color: AppColors.textPrimary),
                  ),
                ),
              ]),
            ),
            if (week.isNotEmpty) ...[
              const SizedBox(height: 8),
              Text('За 7 днів: ${week.length} тривог${week.length >= 15 ? '+' : ''}, разом ${fmtSpan(weekTotal)}',
                  style: TextStyle(fontSize: 12.5, color: AppColors.textSecondary)),
            ],
            const SizedBox(height: 12),
            Text('ОСТАННІ 15 ТРИВОГ',
                style: TextStyle(fontSize: 11, fontWeight: FontWeight.w800, letterSpacing: 1, color: AppColors.textMuted)),
            const SizedBox(height: 6),
            if (list == null)
              const Padding(
                padding: EdgeInsets.all(24),
                child: Center(child: CircularProgressIndicator(strokeWidth: 2)),
              )
            else if (list.isEmpty)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 18),
                child: Text(
                    _failed ? 'Не вдалося завантажити історію — перевір інтернет.' : 'За останні 60 днів тривог тут не було.',
                    textAlign: TextAlign.center,
                    style: TextStyle(color: AppColors.textSecondary)),
              )
            else
              Flexible(
                child: ListView.separated(
                  shrinkWrap: true,
                  itemCount: list.length,
                  separatorBuilder: (_, _) => Divider(height: 1, color: AppColors.divider),
                  itemBuilder: (_, i) {
                    final a = list[i];
                    final d = a.lasted(now);
                    final s = a.start;
                    final sameDay = a.end == null || (a.end!.day == s.day && a.end!.month == s.month);
                    return Padding(
                      padding: const EdgeInsets.symmetric(vertical: 9),
                      child: Row(children: [
                        Container(
                          width: 10,
                          height: 10,
                          decoration: BoxDecoration(
                            shape: BoxShape.circle,
                            color: a.level >= 2 ? const Color(0xFFC8392F) : const Color(0xFFDDB21E),
                          ),
                        ),
                        const SizedBox(width: 10),
                        Expanded(
                          child: Text(
                            '${_days[s.weekday - 1]} ${_two(s.day)}.${_two(s.month)} · ${_hm(s)} – '
                            '${a.end == null ? 'зараз' : (sameDay ? _hm(a.end!) : '${_two(a.end!.day)}.${_two(a.end!.month)} ${_hm(a.end!)}')}',
                            style: TextStyle(fontSize: 13.5, color: AppColors.textPrimary),
                          ),
                        ),
                        Container(
                          margin: const EdgeInsets.only(right: 10),
                          padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 2),
                          decoration: BoxDecoration(
                            color: (a.level >= 2 ? const Color(0xFFA8322A) : const Color(0xFFCCA116)).withValues(alpha: 0.22),
                            borderRadius: BorderRadius.circular(6),
                          ),
                          child: Text(a.level >= 2 ? 'червона' : 'жовта',
                              style: TextStyle(
                                  fontSize: 11,
                                  fontWeight: FontWeight.w800,
                                  color: a.level >= 2 ? const Color(0xFFFF6B5E) : const Color(0xFFE7BE3A))),
                        ),
                        Text(a.end == null ? 'триває ${fmtSpan(d)}' : fmtSpan(d),
                            style: TextStyle(
                                fontSize: 13,
                                fontWeight: FontWeight.w700,
                                color: a.end == null ? AppColors.threat : AppColors.textSecondary)),
                      ]),
                    );
                  },
                ),
              ),
          ]),
        ),
      ),
    );
  }
}
