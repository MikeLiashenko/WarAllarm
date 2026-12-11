import 'dart:math' show pi;

import 'package:flutter/material.dart';

/// The WarAlarm mark: blue-over-yellow squircle, a black shield with a white
/// rim and a gold ballistic missile with a red warhead diving across it.
///
/// No tryzub or other state symbols: Google Play rejected the icon with the
/// tryzub (11.12.2026, impersonation policy — "image of a government institution").
///
/// One painter for everything: the in-app [BrandMark], and the launcher /
/// Windows / web icons rendered by `tool/render_icon_test.dart`.
class BrandIconPainter extends CustomPainter {
  const BrandIconPainter({this.square = false, this.safeZone = true});

  /// Full-bleed square tile with the shield inside the 80% safe zone
  /// (maskable web icons: the launcher cuts its own shape).
  final bool square;

  /// With [square]: shrink the emblem into the 80% safe zone. iOS rounds the
  /// corners itself and cuts much less, so its icon keeps the emblem full size.
  final bool safeZone;

  static const _blue1 = Color(0xFF2A7BE0);
  static const _blue2 = Color(0xFF0B4DA2);
  static const _yellow1 = Color(0xFFFFD94A);
  static const _yellow2 = Color(0xFFF6B600);
  static const _gold1 = Color(0xFFFFE566);
  static const _gold2 = Color(0xFFF0AE00);

  @override
  void paint(Canvas canvas, Size size) {
    final s = size.shortestSide;
    canvas.save();
    canvas.translate((size.width - s) / 2, (size.height - s) / 2);

    // Flag tile: blue over yellow.
    final full = Rect.fromLTWH(0, 0, s, s);
    final tile = square ? RRect.fromRectXY(full, 0, 0) : RRect.fromRectAndRadius(full, Radius.circular(s * 0.23));
    canvas.save();
    canvas.clipRRect(tile);
    final top = Rect.fromLTWH(0, 0, s, s / 2), bottom = Rect.fromLTWH(0, s / 2, s, s / 2);
    canvas.drawRect(top, Paint()..shader = const LinearGradient(
        begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [_blue1, _blue2]).createShader(top));
    canvas.drawRect(bottom, Paint()..shader = const LinearGradient(
        begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [_yellow1, _yellow2]).createShader(bottom));
    canvas.restore();

    // Emblem; in the maskable square it shrinks into the safe zone.
    if (square && safeZone) {
      canvas.translate(s * 0.1, s * 0.1);
      canvas.scale(0.8);
    }
    final shield = _shield(s);
    canvas.drawShadow(shield, Colors.black, s * 0.02, false);
    canvas.drawPath(shield, Paint()..shader = const LinearGradient(
        begin: Alignment.topCenter, end: Alignment.bottomCenter,
        colors: [Color(0xFF1A1F29), Color(0xFF05070B)]).createShader(shield.getBounds()));
    canvas.drawPath(shield, Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = s * 0.024
      ..strokeJoin = StrokeJoin.round
      ..color = Colors.white);

    // Ballistic missile diving down-right: gold body and fins, red warhead.
    // Drawn nose-up (x, y in tile units) and turned 145° about the shield centre.
    Path poly(List<double> xy) {
      final p = Path()..moveTo(xy[0] * s, xy[1] * s);
      for (var i = 2; i < xy.length; i += 2) {
        p.lineTo(xy[i] * s, xy[i + 1] * s);
      }
      return p..close();
    }

    canvas.save();
    canvas.translate(s * 0.5, s * 0.5);
    canvas.rotate(145 * pi / 180);
    canvas.scale(1.05);
    canvas.translate(-s * 0.5, -s * 0.41);
    final gold = Paint()..shader = const LinearGradient(
        begin: Alignment.topCenter, end: Alignment.bottomCenter,
        colors: [_gold1, _gold2]).createShader(Rect.fromLTWH(0, s * 0.13, s, s * 0.56));
    canvas.drawPath(poly(const [.444, .30, .556, .30, .556, .66, .444, .66]), gold);
    canvas.drawPath(poly(const [.444, .55, .385, .64, .385, .69, .444, .66]), gold);
    canvas.drawPath(poly(const [.556, .55, .615, .64, .615, .69, .556, .66]), gold);
    final nose = Path()
      ..moveTo(s * .5, s * .13)
      ..cubicTo(s * .54, s * .17, s * .556, s * .23, s * .556, s * .30)
      ..lineTo(s * .444, s * .30)
      ..cubicTo(s * .444, s * .23, s * .46, s * .17, s * .5, s * .13)
      ..close();
    canvas.drawPath(nose, Paint()..shader = const LinearGradient(
        begin: Alignment.topCenter, end: Alignment.bottomCenter,
        colors: [Color(0xFFFF5A4A), Color(0xFFD8261C)]).createShader(Rect.fromLTWH(0, s * 0.13, s, s * 0.17)));
    canvas.restore();
    canvas.restore();
  }

  // Shield: a peak on top with concave shoulders, straight sides, pointed bottom.
  Path _shield(double s) => Path()
    ..moveTo(s * 0.5, s * 0.13)
    ..cubicTo(s * 0.585, s * 0.212, s * 0.685, s * 0.243, s * 0.772, s * 0.25)
    ..quadraticBezierTo(s * 0.8, s * 0.253, s * 0.8, s * 0.282)
    ..lineTo(s * 0.8, s * 0.47)
    ..cubicTo(s * 0.8, s * 0.68, s * 0.67, s * 0.8, s * 0.5, s * 0.89)
    ..cubicTo(s * 0.33, s * 0.8, s * 0.2, s * 0.68, s * 0.2, s * 0.47)
    ..lineTo(s * 0.2, s * 0.282)
    ..quadraticBezierTo(s * 0.2, s * 0.253, s * 0.228, s * 0.25)
    ..cubicTo(s * 0.315, s * 0.243, s * 0.415, s * 0.212, s * 0.5, s * 0.13)
    ..close();

  @override
  bool shouldRepaint(BrandIconPainter old) => old.square != square || old.safeZone != safeZone;
}

/// The app mark as a widget (navigation rail, menu).
class BrandMark extends StatelessWidget {
  const BrandMark({super.key, this.size = 34});
  final double size;

  @override
  Widget build(BuildContext context) {
    return DecoratedBox(
      decoration: BoxDecoration(
        borderRadius: BorderRadius.circular(size * 0.23),
        boxShadow: [
          BoxShadow(
              color: const Color(0xFF2A7BE0).withValues(alpha: 0.25),
              blurRadius: 14,
              spreadRadius: -4),
        ],
      ),
      child: SizedBox(
        width: size,
        height: size,
        child: const CustomPaint(painter: BrandIconPainter()),
      ),
    );
  }
}
