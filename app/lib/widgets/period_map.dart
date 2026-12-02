import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:provider/provider.dart';

import '../data/oblast_lookup.dart';
import '../domain/period_summary.dart';
import '../domain/target_log.dart';
import '../screens/analytics_screen.dart' show ChartCard;
import '../services/rtdb_service.dart';
import '../theme/app_colors.dart';

/// 🗺 Мапа періоду: області — за тривалістю тривоги, поверх — ЦІЛІ всіх типів
/// (журнал цілей сервера, як на карті ночі бота): шахеди, реактивні, крилаті, балістика
/// з місця пуску, КАБ, авіація, пуски… + вибухи й сповіщення громад. Типи вмикаються в легенді.
class PeriodMap extends StatefulWidget {
  const PeriodMap({super.key, required this.s});
  final PeriodSummary s;

  @override
  State<PeriodMap> createState() => _PeriodMapState();
}

class _PeriodMapState extends State<PeriodMap> {
  List<TargetPoint>? _pts;
  bool _loading = true;
  String? _loadedFor;
  final Set<String> _off = {'notes'}; // вимкнені шари (сповіщення громад — за замовчуванням ні, якщо є цілі)

  String get _key => '${widget.s.from.millisecondsSinceEpoch ~/ 60000}_${widget.s.to.millisecondsSinceEpoch ~/ 600000}';

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void didUpdateWidget(PeriodMap old) {
    super.didUpdateWidget(old);
    if (_key != _loadedFor) _load();
  }

  Future<void> _load() async {
    final k = _key;
    _loadedFor = k;
    setState(() => _loading = true);
    final pts = await TargetLogRepo.load(context.read<RtdbService>(), widget.s.from, widget.s.to);
    if (!mounted || k != _key) return;
    setState(() {
      _pts = pts;
      _loading = false;
    });
  }

  /// Скільки «було» кожного типу (сума ×N; сервер уже злив ту саму ціль у постах поспіль).
  Map<String, int> get _counts {
    final m = <String, int>{};
    for (final p in _pts ?? const <TargetPoint>[]) {
      m[p.cat] = (m[p.cat] ?? 0) + p.n;
    }
    return m;
  }

  void _toggle(String id) => setState(() => _off.contains(id) ? _off.remove(id) : _off.add(id));

  void _openFull() {
    Navigator.of(context).push(MaterialPageRoute<void>(
      fullscreenDialog: true,
      builder: (ctx) => Scaffold(
        backgroundColor: AppColors.isDark ? const Color(0xFF0B1018) : const Color(0xFFF2F5F9),
        appBar: AppBar(title: const Text('Мапа періоду', style: TextStyle(fontSize: 16))),
        body: InteractiveViewer(
          maxScale: 8,
          child: Center(
            child: AspectRatio(
              aspectRatio: _PeriodMapPainter.aspect,
              child: CustomPaint(painter: _painter()),
            ),
          ),
        ),
      ),
    ));
  }

  _PeriodMapPainter _painter() => _PeriodMapPainter(
        widget.s,
        _pts ?? const [],
        {..._off},
        AppColors.isDark,
        notes: _pts == null || !_off.contains('notes'),
      );

  @override
  Widget build(BuildContext context) {
    final counts = _counts;
    final hasT = _pts != null;
    final imp = widget.s.count('impact');
    final notesN = widget.s.notes.where((n) => n.kind != 'impact').length;
    Widget chip(String id, String name, Color c, int n, {bool ring = false}) {
      final on = !_off.contains(id);
      return InkWell(
        borderRadius: BorderRadius.circular(20),
        onTap: () => _toggle(id),
        child: AnimatedOpacity(
          duration: const Duration(milliseconds: 150),
          opacity: on ? 1 : 0.38,
          child: Container(
            padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 5),
            decoration: BoxDecoration(
              borderRadius: BorderRadius.circular(20),
              color: c.withValues(alpha: on ? 0.13 : 0.05),
              border: Border.all(color: c.withValues(alpha: on ? 0.5 : 0.2)),
            ),
            child: Row(mainAxisSize: MainAxisSize.min, children: [
              Container(
                width: 9,
                height: 9,
                decoration: BoxDecoration(
                  shape: BoxShape.circle,
                  color: ring ? Colors.transparent : c,
                  border: ring ? Border.all(color: c, width: 2) : null,
                ),
              ),
              const SizedBox(width: 6),
              Text(name, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, color: AppColors.textPrimary)),
              if (n > 0) ...[
                const SizedBox(width: 5),
                Text('$n', style: TextStyle(fontSize: 12, fontWeight: FontWeight.w800, color: AppColors.textSecondary)),
              ],
            ]),
          ),
        ),
      );
    }

    return ChartCard(
      title: 'Мапа періоду',
      subtitle: hasT
          ? 'Цілі за типами (як у бота) · області — довше тривога, насиченіше'
          : _loading
              ? 'Завантажую цілі…'
              : 'Журналу цілей за цей період ще немає — показано сповіщення громад',
      icon: Icons.map_outlined,
      accent: AppColors.night,
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        GestureDetector(
          onTap: _openFull,
          child: AspectRatio(
            aspectRatio: _PeriodMapPainter.aspect,
            child: CustomPaint(painter: _painter()),
          ),
        ),
        const SizedBox(height: 10),
        Wrap(spacing: 6, runSpacing: 6, children: [
          if (hasT)
            for (final c in kTargetCats)
              if ((counts[c.id] ?? 0) > 0) chip(c.id, c.name, c.color, counts[c.id]!, ring: c.id == 'launch'),
          if (imp > 0) chip('impact', 'Вибухи', const Color(0xFFFF3D00), imp),
          if (hasT && notesN > 0) chip('notes', 'Сповіщення громад', const Color(0xFF90A4AE), notesN),
        ]),
        if (hasT && counts.isEmpty)
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: Text('Цілей за період не було 🟢', style: TextStyle(fontSize: 12.5, color: AppColors.textSecondary)),
          ),
        const SizedBox(height: 6),
        Text('Торкніться типу, щоб сховати / показати · мапу — щоб збільшити',
            style: TextStyle(fontSize: 11.5, color: AppColors.textMuted)),
      ]),
    );
  }
}

class _PeriodMapPainter extends CustomPainter {
  _PeriodMapPainter(this.s, this.pts, this.off, this.dark, {required this.notes});
  final PeriodSummary s;
  final List<TargetPoint> pts;
  final Set<String> off;
  final bool dark, notes;

  // Трохи Росії й Білорусі — щоб влізли місця пусків (Курськ, Бєлгород, Брянськ, Приморсько-Ахтарськ).
  static const _lon0 = 22.1, _lon1 = 41.0, _lat0 = 44.2, _lat1 = 53.3;
  static final double _k = math.cos(48.6 * math.pi / 180);
  static double get aspect => (_lon1 - _lon0) * _k / (_lat1 - _lat0);

  @override
  void paint(Canvas canvas, Size size) {
    final wDeg = (_lon1 - _lon0) * _k, hDeg = _lat1 - _lat0;
    final scale = math.min(size.width / wDeg, size.height / hDeg);
    final ox = (size.width - wDeg * scale) / 2, oy = (size.height - hDeg * scale) / 2;
    Offset p(double lon, double lat) => Offset(ox + (lon - _lon0) * _k * scale, oy + (_lat1 - lat) * scale);
    final u = scale / 40; // масштаб точок: на телефоні ~1, на весь екран більше

    canvas.save();
    canvas.clipRect(Offset.zero & size);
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
        final a = p(r[0][0], r[0][1]);
        path.moveTo(a.dx, a.dy);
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
        // Під цілями області приглушені — щоб точки читались.
        fill = Color.lerp(land, base, (pts.isEmpty ? 0.25 : 0.12) + (pts.isEmpty ? 0.7 : 0.45) * share)!;
      }
      canvas.drawPath(path, Paint()..color = fill);
      canvas.drawPath(path, edge);
    }

    // Сповіщення громад (якщо цілей немає — головний шар, інакше вмикається в легенді).
    if (notes) {
      for (final n in s.notes) {
        if (n.kind == 'impact') continue;
        final c = switch (n.kind) {
          'Drone' => const Color(0xFFFFD54A),
          'Kab' => const Color(0xFFC77DFF),
          _ => const Color(0xFFFF3B30),
        };
        canvas.drawCircle(p(n.lon, n.lat), (n.kind == 'Drone' ? 1.8 : 2.8) * u,
            Paint()..color = c.withValues(alpha: pts.isEmpty ? 0.6 : 0.45));
      }
    }

    // Цілі — від «дрібних» до найнебезпечніших (балістика зверху).
    for (final c in kTargetCats) {
      if (off.contains(c.id)) continue;
      final l = pts.where((x) => x.cat == c.id);
      if (l.isEmpty) continue;
      final fillP = Paint()..color = c.color.withValues(alpha: c.id == 'shahed' || c.id == 'jet' ? 0.62 : 0.9);
      final line = Paint()
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1.1 * u
        ..color = c.color.withValues(alpha: 0.55);
      for (final x in l) {
        final q = p(x.lon, x.lat);
        final r = (c.r + math.min(3.0, math.log(x.n) / math.ln2)) * u;
        if (x.oLat != null && x.oLon != null) {
          // Балістика: дуга від району пуску до цілі.
          final o = p(x.oLon!, x.oLat!);
          final mid = Offset((o.dx + q.dx) / 2, (o.dy + q.dy) / 2) - Offset(0, (q - o).distance * 0.18);
          canvas.drawPath(Path()..moveTo(o.dx, o.dy)..quadraticBezierTo(mid.dx, mid.dy, q.dx, q.dy), line);
        }
        if (c.id == 'launch') continue; // нижче — одним кружком на місце пуску з підписом
        if (x.approx) {
          // Лише область — блідіше, з обідком: місце неточне.
          canvas.drawCircle(
              q,
              r,
              Paint()
                ..style = PaintingStyle.stroke
                ..strokeWidth = 1 * u
                ..color = c.color.withValues(alpha: 0.5));
          continue;
        }
        canvas.drawCircle(q, r, fillP);
      }
    }

    // Місця пуску шахедів: кружок (більший — більше пусків) і назва «Курськ 24».
    if (!off.contains('launch')) {
      final sites = <String, (double, double, int)>{};
      for (final x in pts.where((x) => x.cat == 'launch')) {
        final name = x.place.replaceAll(' (реакт.)', '');
        final o = sites[name];
        sites[name] = (x.lat, x.lon, (o?.$3 ?? 0) + x.n);
      }
      final lc = dark ? const Color(0xFFE0E0E0) : const Color(0xFF455A64);
      for (final e in sites.entries) {
        final q = p(e.value.$2, e.value.$1);
        final r = (3.5 + math.min(5.0, math.sqrt(e.value.$3) * 0.8)) * u;
        canvas.drawCircle(q, r, Paint()..color = lc.withValues(alpha: 0.15));
        canvas.drawCircle(
            q,
            r,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.8 * u
              ..color = lc.withValues(alpha: 0.9));
        final tp = TextPainter(
          text: TextSpan(
            text: '${e.key} ${e.value.$3}',
            style: TextStyle(fontSize: 9.5 * u, fontWeight: FontWeight.w700, color: lc),
          ),
          textDirection: TextDirection.ltr,
        )..layout();
        // Біля правого краю (Міллерово) — підпис ліворуч від кружка.
        final right = q.dx + r + 3 * u + tp.width <= size.width;
        tp.paint(canvas, q + Offset(right ? r + 3 * u : -(r + 3 * u + tp.width), -tp.height / 2));
      }
    }

    // Вибухи (повідомлення громад): біле ядро в червоному спалаху — не сплутати з реактивними.
    if (!off.contains('impact')) {
      const c = Color(0xFFFF3D00);
      for (final n in s.notes.where((n) => n.kind == 'impact')) {
        final q = p(n.lon, n.lat);
        canvas.drawCircle(q, 7 * u, Paint()..color = c.withValues(alpha: 0.25));
        canvas.drawCircle(
            q,
            4 * u,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.6 * u
              ..color = c);
        canvas.drawCircle(q, 2 * u, Paint()..color = Colors.white);
      }
    }
    canvas.restore();
  }

  @override
  bool shouldRepaint(covariant _PeriodMapPainter old) =>
      old.s != s || old.pts != pts || old.dark != dark || old.notes != notes || old.off.length != off.length || !old.off.containsAll(off);
}
