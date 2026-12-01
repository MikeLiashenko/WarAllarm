import 'package:flutter/material.dart';

import '../data/ukraine_geo.dart';
import '../theme/app_colors.dart';
import 'glass.dart';

/// What the map's colours and markers mean — targets by type (the map's own
/// silhouettes), official alarm fills, trajectories and your place.
class MapLegend extends StatelessWidget {
  const MapLegend({super.key, this.onClose});
  final VoidCallback? onClose;

  static const _kinds = [
    ('shahed', 'Шахед / БпЛА'),
    ('shahed_jet', 'Реактивний шахед'),
    ('banderol', 'Бандероль'),
    ('missile', 'Крилата ракета («ціль»)'),
    ('balist', 'Балістика'),
    ('kab', 'КАБ'),
    ('avia', 'Авіація'),
    ('fpv', 'ФПВ / Ланцет біля фронту'),
    ('other', 'Інше / тип невідомий'),
  ];

  @override
  Widget build(BuildContext context) {
    TextStyle t() => TextStyle(fontSize: 12.5, color: AppColors.textPrimary);
    Widget row(Widget icon, String label) => Padding(
          padding: const EdgeInsets.symmetric(vertical: 3),
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            SizedBox(width: 26, child: Center(child: icon)),
            const SizedBox(width: 8),
            Flexible(child: Text(label, style: t())),
          ]),
        );
    Widget fill(Color c) => Container(
          width: 18,
          height: 12,
          decoration: BoxDecoration(
            color: c.withValues(alpha: 0.6),
            borderRadius: BorderRadius.circular(3),
            border: Border.all(color: c),
          ),
        );
    Widget section(String s) => Padding(
          padding: const EdgeInsets.only(top: 8, bottom: 2),
          child: Text(s.toUpperCase(),
              style: TextStyle(
                  fontSize: 10, fontWeight: FontWeight.w800, letterSpacing: 1, color: AppColors.textMuted)),
        );

    return Glass(
      radius: 18,
      padding: const EdgeInsets.fromLTRB(14, 10, 10, 12),
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 250),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(children: [
              Expanded(
                child: Text('Легенда',
                    style: TextStyle(fontSize: 14, fontWeight: FontWeight.w800, color: AppColors.textPrimary)),
              ),
              if (onClose != null)
                InkResponse(
                  onTap: onClose,
                  radius: 16,
                  child: Icon(Icons.close_rounded, size: 18, color: AppColors.textSecondary),
                ),
            ]),
            section('Цілі'),
            for (final k in _kinds)
              row(ThreatGlyph(k.$1, size: 18, color: kThreatColors[k.$1]), k.$2),
            section('Тривоги'),
            row(fill(const Color(0xFFCC3D4B)), 'Повітряна тривога'),
            row(fill(const Color(0xFFEDC04A)), 'Часткова тривога / загроза'),
            // ⏱ Тривалість: яскравіше — щойно почалась, глибший червоний — триває годинами.
            row(
                Row(mainAxisSize: MainAxisSize.min, children: [
                  for (final c in const [Color(0xFFE8535A), Color(0xFFCC3D4B), Color(0xFFAE3343), Color(0xFF8E2A3C)])
                    Container(width: 6, height: 12, color: c),
                ]),
                'Яскравіше — щойно, глибше — давно (< 30 хв · до 2 год · до 6 год · довше)'),
            row(
                Container(
                  width: 18,
                  height: 12,
                  decoration: BoxDecoration(color: const Color(0x4DFF3B30), borderRadius: BorderRadius.circular(6)),
                ),
                'Наша тривога: тут зараз небезпечно — краще не їхати й не ходити'),
            row(const Icon(Icons.circle, size: 12, color: Color(0xFFFF3B30)), 'Наша тривога у твоєму місці'),
            Padding(
              padding: const EdgeInsets.only(top: 2),
              child: Text('Торкнись району — історія 15 останніх тривог.',
                  style: TextStyle(fontSize: 11, color: AppColors.textMuted)),
            ),
            section('Рух'),
            row(
                SizedBox(
                  width: 22,
                  child: CustomPaint(size: const Size(22, 2), painter: _DashPainter(AppColors.textSecondary)),
                ),
                'Курс / маршрут'),
            row(Icon(Icons.radio_button_unchecked_rounded, size: 16, color: kThreatColors['balist']),
                'Точка удару (балістика, КАБ)'),
            row(Icon(Icons.blur_circular_rounded, size: 16, color: kThreatColors['balist']),
                'Пуск: куди могла долетіти'),
            row(Icon(Icons.circle, size: 10, color: AppColors.primary), 'Ваше місце'),
            const SizedBox(height: 6),
            Text('«?» біля «з …» — район пуску оцінено, канал його не назвав.',
                style: TextStyle(fontSize: 11, height: 1.3, color: AppColors.textMuted)),
          ],
        ),
      ),
    );
  }
}

class _DashPainter extends CustomPainter {
  _DashPainter(this.color);
  final Color color;

  @override
  void paint(Canvas canvas, Size size) {
    final p = Paint()
      ..color = color
      ..strokeWidth = 2;
    for (var x = 0.0; x < size.width; x += 7) {
      canvas.drawLine(Offset(x, size.height / 2), Offset(x + 4, size.height / 2), p);
    }
  }

  @override
  bool shouldRepaint(_DashPainter old) => old.color != color;
}
