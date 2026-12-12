import 'dart:convert';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';

import '../data/oblast_lookup.dart';
import '../data/ukraine_geo.dart';
import '../data/ukraine_oblasts.dart';
import '../data/ukraine_raions.dart';
import '../services/sat_tiles.dart';
import '../domain/motion.dart';
import '../domain/situation.dart';
import '../models/map_target.dart';
import '../theme/app_colors.dart';
import '../utils/svg_path.dart';

// Geographic bounds of the equirectangular projection — MUST match _Fit.project.
const double _lon0 = 22.14, _lonSpan = 18.09, _lat1 = 52.38, _latSpan = 7.99;

// Official-alert fills. Майже непрозорі чисті тони: напівпрозорий жовтий над темно-синьою сушею давав
// гірчично-оливковий, червоний з домішкою білого — рожевий, з чорним — бурий (1.12, скрін з планшета).
const Color _alarmRed = Color(0xFFA8322A);
const Color _alarmYellow = Color(0xFFCCA116);

/// ⏱ Тривалість: від яскравого (щойно почалась) до глибокого (триває годинами) — у межах одного тону.
// Тони як на офіційній карті (map.ukrainealarm.com): цегляний червоний #7D2A22, золотий #CCA116 (1.12 19:00).
const List<Color> kAlarmRedShades = [Color(0xFFC8392F), Color(0xFFA8322A), Color(0xFF922E26), Color(0xFF7D2A22)];
const List<Color> kAlarmYellowShades = [Color(0xFFDDB21E), Color(0xFFCCA116), Color(0xFFBC9314), Color(0xFFA98412)];

/// Level part of a shaded level ('red#2' → 'red').
String _lvOf(String l) => l.split('#').first;

/// Alarm fill by how long it has lasted (level suffix '#0'…'#3'). No suffix — the usual shade.
/// Над супутником — прозоріше, щоб було видно знімок.
Color _alarmFill(String l, {bool satellite = false}) {
  final red = _lvOf(l) == 'red';
  final i = l.indexOf('#');
  final b = (i < 0 ? 1 : int.tryParse(l.substring(i + 1)) ?? 1).clamp(0, 3);
  final c = (red ? kAlarmRedShades : kAlarmYellowShades)[b];
  // Майже непрозоро: будь-яка прозорість підмішує синю сушу — жовтий стає бежево-гірчичним, червоний рожевим.
  const a = 0.95;
  return c.withValues(alpha: satellite ? a * 0.6 : a);
}

/// Duration bucket: <30 min · 30 min–2 h · 2–6 h · >6 h.
int alarmBucket(int sinceMs, int nowMs) {
  final m = (nowMs - sinceMs) / 60000;
  return m < 30 ? 0 : m < 120 ? 1 : m < 360 ? 2 : 3;
}

/// Fit the geographic bounds into [size] preserving the lon/lat aspect, so the
/// projection matches the oblast polygons exactly (the country is drawn from
/// them — no separate silhouette that could drift out of alignment).
_Fit _geoFit(Size size, [EdgeInsets insets = EdgeInsets.zero]) {
  const pad = 12.0;
  final aW = size.width - 2 * pad - insets.horizontal,
      aH = size.height - 2 * pad - insets.vertical;
  // Correct for longitude compression at Ukraine's latitude (a degree of lon is
  // ~cos(48.4°)≈0.66 of a degree of lat) — otherwise the country looks squashed.
  final midLat = (_lat1 + (_lat1 - _latSpan)) / 2;
  final aspect = (_lonSpan / _latSpan) * math.cos(midLat * math.pi / 180);
  double pw, ph;
  if (aW / aH > aspect) {
    ph = aH;
    pw = ph * aspect;
  } else {
    pw = aW;
    ph = pw / aspect;
  }
  return _Fit(
      s: 1,
      pw: pw,
      ph: ph,
      oX: insets.left + (size.width - insets.horizontal - pw) / 2,
      oY: insets.top + (size.height - insets.vertical - ph) / 2);
}

/// Notifies at most every ~33 ms: target animation at ≤30 fps instead of every vsync.
class _FrameClock extends ChangeNotifier {
  int _last = 0;
  void tick() {
    final n = DateTime.now().millisecondsSinceEpoch;
    if (n - _last >= 33) {
      _last = n;
      notifyListeners();
    }
  }
}

/// City labels drawn by the base layer — redrawn on top where a target icon covers them.
class _LabelSink {
  List<(String, Offset, double, Color, Rect)> items = const [];
}

/// Oblast / raion outlines projected ONCE per size into base (pre-zoom) pixels, then
/// drawn under the pan/zoom transform (no reprojection of ~30k points per frame).
class _BaseGeo {
  _BaseGeo(this.size, this.insets, List<_Oblast> oblasts, List<_Oblast> raions) {
    final fit = _geoFit(size, insets);
    Path poly(_Oblast ob) {
      final p = Path()..fillType = PathFillType.evenOdd;
      for (final ring in ob.rings) {
        for (var i = 0; i < ring.length; i++) {
          final s = fit.project(ring[i].dx, ring[i].dy);
          i == 0 ? p.moveTo(s.dx, s.dy) : p.lineTo(s.dx, s.dy);
        }
        p.close();
      }
      return p;
    }

    for (final ob in oblasts) {
      final p = poly(ob);
      oblastPaths.add((ob.name, p));
      land.addPath(p, Offset.zero);
    }
    for (final r in raions) {
      final p = poly(r);
      raionPaths.add((r.name, p));
      raionBorders.addPath(p, Offset.zero);
      // Which oblast holds this raion (average of its outline points).
      var sx = 0.0, sy = 0.0, n = 0;
      for (final pt in r.rings.first) {
        final q = fit.project(pt.dx, pt.dy);
        sx += q.dx;
        sy += q.dy;
        n++;
      }
      final c = n > 0 ? Offset(sx / n, sy / n) : p.getBounds().center;
      raionOblast.add(oblastPaths.indexWhere((o) => o.$2.contains(c)));
    }
    bounds = Rect.fromPoints(fit.project(_lon0, _lat1), fit.project(_lon0 + _lonSpan, _lat1 - _latSpan));
  }

  final Size size;
  final EdgeInsets insets;
  final oblastPaths = <(String, Path)>[];
  final raionPaths = <(String, Path)>[];
  final land = Path();
  final raionBorders = Path();
  final raionOblast = <int>[]; // per raion: index in oblastPaths, -1 if none
  late final Rect bounds;

  // Raions are simplified one by one, so neighbours leave thin gaps that showed as
  // dark slivers in an alarmed oblast. An alarm area is therefore drawn as
  // «the oblast minus its raions at another level» — oblast outlines are the union
  // of the raions, so it lines up exactly. Cached per (oblast, level, quiet raions).
  final _alarmAreas = <String, Path?>{};

  Path? alarmArea(int oblast, String level, Map<String, String> raionLevel, String Function(String) norm) {
    final quiet = <int>[];
    for (var i = 0; i < raionPaths.length; i++) {
      if (raionOblast[i] == oblast && raionLevel[norm(raionPaths[i].$1)] != level) quiet.add(i);
    }
    final key = '$oblast|$level|${quiet.join(',')}';
    return _alarmAreas.putIfAbsent(key, () {
      if (_alarmAreas.length > 200) _alarmAreas.clear();
      if (quiet.isEmpty) return oblastPaths[oblast].$2;
      final rest = Path()..fillType = PathFillType.evenOdd;
      for (final i in quiet) {
        rest.addPath(raionPaths[i].$2, Offset.zero);
      }
      try {
        return Path.combine(PathOperation.difference, oblastPaths[oblast].$2, rest);
      } catch (_) {
        return null; // fall back to the raion-by-raion fill
      }
    });
  }
}

/// Laid-out label paragraphs, reused across frames (layout + shadow setup was per frame).
final Map<String, ui.Paragraph> _paraCache = {};

void _drawText(Canvas canvas, String s, Offset at, double size, Color color,
    {bool center = false, bool stroke = false, bool bold = false}) {
  final key = '$s|$size|${color.toARGB32()}|$center|$stroke|$bold|${AppColors.isDark}';
  var para = _paraCache[key];
  if (para == null) {
    if (_paraCache.length > 800) _paraCache.clear();
    final builder = ui.ParagraphBuilder(ui.ParagraphStyle(
      textAlign: center ? TextAlign.center : TextAlign.left,
      fontSize: size,
      fontWeight: bold ? FontWeight.w700 : FontWeight.w600,
    ))
      ..pushStyle(ui.TextStyle(color: color))
      ..addText(s);
    para = _paraCache[key] = builder.build()..layout(const ui.ParagraphConstraints(width: 200));
  }
  final dx = center ? at.dx - 100 : at.dx;
  final dy = center ? at.dy - para.height : at.dy - para.height / 2;
  if (stroke) {
    // Halo = the same text in the land colour, nudged around (a blurred shadow per label
    // was a GPU blur pass each — over a hundred per frame on the tablet).
    final hk = '$s|$size|halo|$center|$bold|${AppColors.isDark}';
    var halo = _paraCache[hk];
    if (halo == null) {
      final hb = ui.ParagraphBuilder(ui.ParagraphStyle(
        textAlign: center ? TextAlign.center : TextAlign.left,
        fontSize: size,
        fontWeight: bold ? FontWeight.w700 : FontWeight.w600,
      ))
        ..pushStyle(ui.TextStyle(color: AppColors.mapLand.withValues(alpha: 0.85)))
        ..addText(s);
      halo = _paraCache[hk] = hb.build()..layout(const ui.ParagraphConstraints(width: 200));
    }
    for (final o in const [Offset(-1, -1), Offset(1, -1), Offset(-1, 1), Offset(1, 1), Offset(0, 1.4), Offset(0, -1.4)]) {
      canvas.drawParagraph(halo, Offset(dx, dy) + o);
    }
  }
  canvas.drawParagraph(para, Offset(dx, dy));
}

/// The static map: land, official alarm fills, raion / oblast borders, cities and labels.
/// Repaints only when the view, the alarms or the theme change — not with every target frame.
class _BasePainter extends CustomPainter {
  _BasePainter({
    required this.geo,
    required this.scale,
    required this.tx,
    required this.ty,
    required this.oblastWhole,
    required this.raionLevels,
    required this.insets,
    required this.light,
    required this.dark,
    required this.sink,
    this.satellite = false,
  });

  final _BaseGeo geo;
  /// 🛰 Satellite under the map: no land fill (the imagery is the land).
  final bool satellite;
  final double scale, tx, ty;
  final Map<String, String> oblastWhole, raionLevels;
  final EdgeInsets insets;
  final bool light; // while panning / zooming: skip the costly border glow
  final bool dark;
  final _LabelSink sink;

  static final Set<MapCity> _bigSet = kBigCities.toSet();

  @override
  void paint(Canvas canvas, Size size) {
    final fit = _geoFit(size, insets);
    Offset toScreen(Offset b) => Offset(tx + scale * b.dx, ty + scale * b.dy);
    final px = 1 / scale; // one screen pixel in base units

    canvas.save();
    canvas.translate(tx, ty);
    canvas.scale(scale);
    // Land: a soft vertical gradient so the country reads as a raised surface
    // on the dark sea, plus a faint outer glow along the border.
    if (!light && !satellite) {
      canvas.drawPath(
          geo.land,
          Paint()
            ..color = AppColors.primary.withValues(alpha: AppColors.isDark ? 0.10 : 0.08)
            ..maskFilter = MaskFilter.blur(BlurStyle.normal, 18 * px));
    }
    if (!satellite) {
      canvas.drawPath(
        geo.land,
        Paint()
          ..shader = LinearGradient(
            begin: Alignment.topCenter,
            end: Alignment.bottomCenter,
            colors: [
              Color.lerp(AppColors.mapLand, Colors.white, AppColors.isDark ? 0.05 : 0)!,
              AppColors.mapLand,
            ],
          ).createShader(geo.bounds));
    }
    // Official shading — fill a WHOLE oblast only when the whole oblast is under
    // alarm (like the official map). Per-raion alarms are drawn below.
    for (final (name, path) in geo.oblastPaths) {
      final lvl = oblastWhole[name];
      if (lvl == null) continue;
      canvas.drawPath(path, Paint()..color = _alarmFill(lvl, satellite: satellite));
    }
    // --- Raion split: fill alarmed raions individually + faint raion borders,
    //     so partially-alarmed oblasts show WHICH raions (official-style). ---
    final raiLvl = <String, String>{for (final e in raionLevels.entries) _MapPainter._napo(e.key): e.value};
    if (raiLvl.isNotEmpty) {
      final done = <String>{}; // oblast|level already filled as one area
      for (var i = 0; i < geo.raionPaths.length; i++) {
        final (name, path) = geo.raionPaths[i];
        final lvl = raiLvl[_MapPainter._napo(name)];
        if (lvl == null) continue;
        final paint = Paint()..color = _alarmFill(lvl, satellite: satellite);
        final ob = geo.raionOblast[i];
        if (ob >= 0) {
          final whole = oblastWhole[geo.oblastPaths[ob].$1];
          if (whole != null && _lvOf(whole) == _lvOf(lvl)) continue; // already filled whole
          if (!done.add('$ob|$lvl')) continue;
          final area = geo.alarmArea(ob, lvl, raiLvl, _MapPainter._napo);
          if (area != null) {
            canvas.drawPath(area, paint);
            continue;
          }
          done.remove('$ob|$lvl');
        }
        canvas.drawPath(path, paint);
      }
    }
    canvas.drawPath(
        geo.raionBorders,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = 0.5 * px
          ..strokeJoin = StrokeJoin.round
          ..color = const Color(0xFF8296B4).withValues(alpha: 0.28));
    // Oblast borders (also the country outline — the outer edges).
    canvas.drawPath(
        geo.land,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = px
          ..strokeJoin = StrokeJoin.round
          ..color = AppColors.primary.withValues(alpha: 0.5));
    // Colored edge on wholly-alarmed oblasts, on top of the blue border.
    for (final (name, path) in geo.oblastPaths) {
      final lvl = oblastWhole[name];
      if (lvl == null) continue;
      final red = _lvOf(lvl) == 'red';
      canvas.drawPath(
          path,
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 1.3 * px
            ..strokeJoin = StrokeJoin.round
            ..color = (red ? _alarmRed : _alarmYellow).withValues(alpha: 0.9));
    }
    canvas.restore();

    // --- Cities / towns / villages (tiered by zoom, thinned + de-cluttered) ---
    // kCities is sorted big→small, so important places claim dots/labels first.
    final placed = <Rect>[]; // label boxes already drawn (collision avoidance)
    // Drawn city labels — redrawn on top where a target icon covers them («…цьк»).
    final cityLabels = <(String, Offset, double, Color, Rect)>[];
    final dotCell = <int, int>{}; // per-grid-cell village dot cap (even density)
    final dotFill = Paint()..color = AppColors.primary;
    final dotVillage = Paint()..color = AppColors.textMuted;
    final dotRim = Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1
      ..color = AppColors.mapLand;
    for (final c in kCities) {
      if (isLatinName(c.name)) continue; // «Desna», «… Microdistrict» — англ. дублі
      // Country zoom: real big cities only (tier 0 also holds city districts,
      // and villages share big-city names) — see kBigCities.
      final big = c.tier <= 1 && _bigSet.contains(c);
      final show = big ||
          (c.tier <= 1 && !isCityDistrict(c.name) && scale >= 1.7) ||
          (c.tier == 0 && scale >= 1.7) ||
          (c.tier == 2 && scale >= 2.8) ||
          (c.tier == 3 && scale >= 4.2);
      if (!show) continue;
      final p = toScreen(fit.project(c.lon, c.lat));
      if (p.dx < -30 || p.dx > size.width + 30 || p.dy < -20 || p.dy > size.height + 20) continue;
      final village = c.tier == 3;

      // Even out village dot density: cap per ~46px screen cell.
      if (village) {
        final cell = (p.dx ~/ 46) * 100000 + (p.dy ~/ 46);
        final n = dotCell[cell] ?? 0;
        if (n >= 2) continue;
        dotCell[cell] = n + 1;
      }

      final r = c.tier == 0
          ? 2.4
          : c.tier == 1
              ? 1.9
              : c.tier == 2
                  ? 1.4
                  : 1.0;
      canvas.drawCircle(p, r, village ? dotVillage : dotFill);
      canvas.drawCircle(p, r, dotRim);

      if (village && scale < 5.2) continue; // village labels only when close
      final fs = c.tier == 0
          ? 10.5
          : c.tier == 1
              ? 9.0
              : c.tier == 2
                  ? 7.5
                  : 6.5;
      // Skip a label if it would overlap one already drawn.
      final w = c.name.length * fs * 0.6 + 4;
      final h = fs * 1.2;
      // Near the screen edge (Луганськ on a phone) slide the label inwards
      // instead of letting it be cut to «Луганс».
      final cx = size.width > w + 4 ? p.dx.clamp(w / 2 + 2, size.width - w / 2 - 2).toDouble() : p.dx;
      final box = Rect.fromCenter(center: Offset(cx, p.dy - (r + 3) - h / 2), width: w, height: h);
      var clash = false;
      for (final o in placed) {
        if (box.overlaps(o)) {
          clash = true;
          break;
        }
      }
      if (clash) continue;
      placed.add(box.inflate(1));
      final labelColor = village ? AppColors.textSecondary : AppColors.textPrimary;
      _drawText(canvas, cityLabel(c.name), Offset(cx, p.dy - (r + 3)), fs, labelColor, center: true, stroke: true);
      cityLabels.add((cityLabel(c.name), Offset(cx, p.dy - (r + 3)), fs, labelColor, box));
    }
    sink.items = cityLabels;
  }

  @override
  bool shouldRepaint(_BasePainter old) =>
      old.geo != geo ||
      old.scale != scale ||
      old.tx != tx ||
      old.ty != ty ||
      old.light != light ||
      old.dark != dark ||
      !mapEquals(old.oblastWhole, oblastWhole) ||
      !mapEquals(old.raionLevels, raionLevels) ||
      old.satellite != satellite;
}

/// Full custom-painted Ukraine threat map — Ukraine silhouette, tiered cities,
/// detailed rotated target silhouettes, AI course prediction, ×N clusters,
/// pulsing home marker, pan/zoom and dead-reckoning target movement.
///
/// A faithful Flutter port of the SVG map in `src/Reader/MapWriter.cs`.
class UkraineMap extends StatefulWidget {
  const UkraineMap({
    super.key,
    required this.targets,
    required this.home,
    required this.homeName,
    this.audibilityKm = 0,
    this.showAudibility = false,
    this.oblastLevels = const {},
    this.raionLevels = const {},
    this.oblastWhole = const {},
    this.showControls = true,
    this.showLegend = true,
    this.insets = EdgeInsets.zero,
    this.dimTargets = false,
    this.selectedId,
    this.followId,
    this.onTargetTap,
    this.onUserMove,
    this.raionSince = const {},
    this.oblastSince = const {},
    this.satellite = false,
    this.dangerZones = true,
    this.smartPlaces = const [],
    this.onRaionTap,
  });

  /// ⏱ When each running alarm began (ms): raion name / oblast polygon name. The fill is
  /// light for a fresh alarm and darker the longer it lasts.
  final Map<String, int> raionSince;
  final Map<String, int> oblastSince;

  /// 🛰 Satellite imagery instead of our land fill (borders, alarms, targets stay on top).
  final bool satellite;

  /// 🔴 «Our» smart alarm: red spots where it is dangerous right now (around each live
  /// target and a few minutes ahead along its course) — better not to go there; and the
  /// user's places where WarAlarm's own alarm is on (pulsing red marker + alarm radius).
  final bool dangerZones;
  final List<({double lat, double lon, String name, double radiusKm})> smartPlaces;

  /// Tap on a raion (no target under the finger): its name and the tap point.
  final void Function(String raion, double lat, double lon)? onRaionTap;

  /// Picked target (highlighted) and the one the camera follows (by id).
  final String? selectedId;
  final String? followId;

  /// Tap on the map: the target under the finger, or null for empty map.
  final ValueChanged<MapTarget?>? onTargetTap;

  /// The user dragged / zoomed the map themselves (e.g. to stop following).
  final VoidCallback? onUserMove;

  final bool showControls;
  final bool showLegend;

  /// Screen area covered by floating UI — the country is fitted into the rest.
  final EdgeInsets insets;

  /// Draw targets faded (stale snapshot: last known positions, not live).
  final bool dimTargets;

  final List<MapTarget> targets;
  final ({double lat, double lon}) home;
  final String homeName;
  final double audibilityKm;
  final bool showAudibility;

  /// Official air-raid status: oblast polygon name -> 'red' | 'yellow'.
  final Map<String, String> oblastLevels;

  /// Raion-level split (like the official map): "X район" -> 'red' | 'yellow'.
  final Map<String, String> raionLevels;

  /// Oblasts under alarm as a WHOLE (filled entirely): "n" -> 'red' | 'yellow'.
  final Map<String, String> oblastWhole;

  @override
  State<UkraineMap> createState() => UkraineMapState();
}

class UkraineMapState extends State<UkraineMap>
    with SingleTickerProviderStateMixin {
  late final Map<String, List<_FigPathPart>> _figs;
  late final List<_Oblast> _oblasts;
  late final List<_Oblast> _raions;
  late final AnimationController _anim;
  // The tablet (120 Hz) repainted the whole map 120×/s and lagged until it crashed: targets
  // now animate at ≤30 fps, and the static map (land, alarms, cities) lives in its own
  // layer that repaints only when the view or the alarms change.
  final _clock = _FrameClock();
  final _labels = _LabelSink();
  // Impeller (Android) has no raster cache: even an unchanged layer re-tessellated ~30k
  // border points and re-blurred every label shadow each frame. So the static map is drawn
  // ONCE into an image; frames just blit it (moved / scaled while panning) and it is
  // re-rendered at most every 0.3 s during a gesture and right after it.
  ui.Image? _baseImg;
  ({double s, double tx, double ty})? _baseView;
  Object? _baseKey;
  bool _baseBusy = false;
  int _baseAt = 0;
  _BaseGeo? _geo;
  bool _interacting = false;

  double _scale = 1;
  double _tx = 0, _ty = 0;
  Size _size = Size.zero;
  bool _focused = false;

  // Gesture bookkeeping.
  double _startScale = 1;
  Offset _startT = Offset.zero;
  Offset _focalBase = Offset.zero;

  // --- Target picking & following ---
  String? _followStarted;

  /// Screen position of a target right now (same projection + motion as the painter).
  Offset _screenOf(MapTarget t) {
    final mo = motionOf(t, DateTime.now().millisecondsSinceEpoch, frozen: widget.dimTargets);
    final b = _geoFit(_size, widget.insets).project(mo.lon, mo.lat);
    return Offset(_tx + _scale * b.dx, _ty + _scale * b.dy);
  }

  /// The target under [local] (nearest within ~28 px), or null.
  MapTarget? targetAt(Offset local) {
    MapTarget? best;
    var bd = 28.0;
    for (final t in widget.targets) {
      final d = (_screenOf(t) - local).distance;
      if (d < bd) {
        bd = d;
        best = t;
      }
    }
    return best;
  }

  /// Keep the followed target in the middle of the visible map (every frame).
  void _followTick() {
    final id = widget.followId;
    if (id == null) {
      _followStarted = null;
      return;
    }
    final t = widget.targets.where((x) => x.id == id).firstOrNull;
    if (t == null) return;
    if (_followStarted != id) {
      _followStarted = id;
      if (_scale < 3.5) _scale = 3.5; // come closer once when following starts
    }
    final mo = motionOf(t, DateTime.now().millisecondsSinceEpoch, frozen: widget.dimTargets);
    final b = _geoFit(_size, widget.insets).project(mo.lon, mo.lat);
    final c = Offset(widget.insets.left + (_size.width - widget.insets.horizontal) / 2,
        widget.insets.top + (_size.height - widget.insets.vertical) / 2);
    _tx = c.dx - _scale * b.dx;
    _ty = c.dy - _scale * b.dy;
  }

  // --- Public controls (the screen draws its own glass buttons) ---
  void zoomIn() => _zoomAt(_size.center(Offset.zero), 1.35);
  void zoomOut() => _zoomAt(_size.center(Offset.zero), 1 / 1.35);
  void resetView() => setState(() => _autoFocus(_size));

  /// Centre a point in the visible map, zooming in to at least [scale].
  void focusOn(double lat, double lon, {double scale = 3.5}) => setState(() {
        if (_scale < scale) _scale = scale;
        final b = _geoFit(_size, widget.insets).project(lon, lat);
        final c = Offset(widget.insets.left + (_size.width - widget.insets.horizontal) / 2,
            widget.insets.top + (_size.height - widget.insets.vertical) / 2);
        _tx = c.dx - _scale * b.dx;
        _ty = c.dy - _scale * b.dy;
      });

  @override
  void initState() {
    super.initState();
    _figs = _buildFigs();
    _oblasts = _parsePolys(kOblastsJson);
    _raions = _parsePolys(kRaionsJson);
    _anim = AnimationController(
      vsync: this,
      duration: const Duration(milliseconds: 1600),
    )
      ..addListener(_clock.tick)
      ..repeat();
    SatTiles.instance.addListener(_onSat);
  }

  void _onSat() {
    if (mounted && widget.satellite) setState(() {});
  }

  /// Levels with a duration suffix ('red#2') — for the shaded fills.
  Map<String, String> _shaded(Map<String, String> levels, Map<String, int> since) {
    if (since.isEmpty) return levels;
    final now = DateTime.now().millisecondsSinceEpoch;
    final norm = {for (final e in since.entries) _MapPainter._napo(e.key).toLowerCase(): e.value};
    return {
      for (final e in levels.entries)
        e.key: norm[_MapPainter._napo(e.key).toLowerCase()] is int
            ? '${e.value}#${alarmBucket(norm[_MapPainter._napo(e.key).toLowerCase()]!, now)}'
            : e.value,
    };
  }

  /// Tap on empty map → the raion under the finger.
  void _raionTap(Offset local) {
    final geo = _geo;
    if (geo == null || widget.onRaionTap == null) return;
    final b = (local - Offset(_tx, _ty)) / _scale;
    final ll = _geoFit(_size, widget.insets).unproject(b);
    // Київ і Севастополь — міста без району: окремий «район» за полігоном міста.
    if (cityAsRaion(ll.dy, ll.dx) case final city?) {
      widget.onRaionTap!(city, ll.dy, ll.dx);
      return;
    }
    for (final (name, path) in geo.raionPaths) {
      if (!path.contains(b)) continue;
      widget.onRaionTap!(name, ll.dy, ll.dx);
      return;
    }
  }

  List<_Oblast> _parsePolys(String json) {
    final data = jsonDecode(json) as List;
    final out = <_Oblast>[];
    for (final o in data) {
      final rings = <List<Offset>>[];
      for (final ring in (o['r'] as List)) {
        rings.add([
          for (final p in (ring as List))
            Offset((p[0] as num).toDouble(), (p[1] as num).toDouble()),
        ]);
      }
      out.add(_Oblast((o['n'] ?? '').toString(), rings));
    }
    return out;
  }

  Map<String, List<_FigPathPart>> _buildFigs() {
    final cats = ['shahed', 'shahed_jet', 'banderol', 'missile', 'balist', 'kab', 'avia', 'fpv', 'other'];
    final out = <String, List<_FigPathPart>>{};
    for (final c in cats) {
      out[c] = figParts(c)
          .map((p) => _FigPathPart(
                parseSvgPath(p.d),
                figPartIsDark(p)
                    ? const Color(0x800C101A)
                    : figPartIsLight(p)
                        ? const Color(0xB8FFFFFF)
                        : null,
                figPartIsBody(p),
              ))
          .toList();
    }
    return out;
  }

  @override
  void dispose() {
    SatTiles.instance.removeListener(_onSat);
    _anim.dispose();
    _clock.dispose();
    _baseImg?.dispose();
    super.dispose();
  }

  String _levelsKey(Map<String, String> m) =>
      (m.entries.map((e) => '${e.key}=${e.value}').toList()..sort()).join(',');

  /// Re-render the static map image when the view, alarms or theme changed.
  void _renderBase(_BaseGeo geo, double dpr) {
    if (_size.isEmpty || _baseBusy) return;
    final whole = _shaded(widget.oblastWhole, widget.oblastSince);
    final rai = _shaded(widget.raionLevels, widget.raionSince);
    final key = (_scale, _tx, _ty, _size, widget.insets, AppColors.isDark, _interacting,
        _levelsKey(whole), _levelsKey(rai), widget.satellite);
    if (key == _baseKey) return;
    final now = DateTime.now().millisecondsSinceEpoch;
    if (_interacting && _baseImg != null && now - _baseAt < 300) return;
    _baseBusy = true;
    _baseAt = now;
    final view = (s: _scale, tx: _tx, ty: _ty);
    final ratio = math.min(dpr, 2.0);
    final rec = ui.PictureRecorder();
    final c = Canvas(rec)..scale(ratio);
    _BasePainter(
      geo: geo,
      scale: view.s,
      tx: view.tx,
      ty: view.ty,
      oblastWhole: whole,
      raionLevels: rai,
      insets: widget.insets,
      light: _interacting,
      dark: AppColors.isDark,
      sink: _labels,
      satellite: widget.satellite,
    ).paint(c, _size);
    final pic = rec.endRecording();
    pic.toImage((_size.width * ratio).ceil(), (_size.height * ratio).ceil()).then((img) {
      pic.dispose();
      _baseBusy = false;
      if (!mounted) {
        img.dispose();
        return;
      }
      final old = _baseImg;
      setState(() {
        _baseImg = img;
        _baseView = view;
        _baseKey = key;
      });
      if (old != null) WidgetsBinding.instance.addPostFrameCallback((_) => old.dispose());
    }, onError: (_) {
      pic.dispose();
      _baseBusy = false;
    });
  }

  // --- Projection helpers (recomputed from current size) ----------------------

  void _autoFocus(Size size) {
    // Default view = the WHOLE country, centred and evenly proportioned (like the
    // clean bot map). Zoom in with pinch / wheel / the + button to see towns and
    // villages. This keeps the default map recognisable and uncluttered.
    _scale = 1;
    _tx = 0;
    _ty = 0;
  }

  void _zoomAt(Offset center, double factor) {
    final ns = (_scale * factor).clamp(1.0, 8.0);
    final base = (center - Offset(_tx, _ty)) / _scale;
    setState(() {
      _scale = ns;
      _tx = center.dx - ns * base.dx;
      _ty = center.dy - ns * base.dy;
    });
  }

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(
      builder: (context, constraints) {
        final size = Size(constraints.maxWidth, constraints.maxHeight);
        if (size != _size) {
          _size = size;
          if (!_focused && size.width > 0) {
            _autoFocus(size);
            _focused = true;
          }
        }
        return Stack(
          children: [
            Listener(
              onPointerSignal: (s) {
                if (s is PointerScrollEvent) {
                  final f = s.scrollDelta.dy < 0 ? 1.15 : 1 / 1.15;
                  _zoomAt(s.localPosition, f);
                }
              },
              child: GestureDetector(
              onTapUp: (d) {
                final t = targetAt(d.localPosition);
                widget.onTargetTap?.call(t);
                if (t == null) _raionTap(d.localPosition);
              },
              onScaleStart: (d) {
                _interacting = true;
                _startScale = _scale;
                _startT = Offset(_tx, _ty);
                _focalBase = (d.localFocalPoint - _startT) / _startScale;
              },
              onScaleUpdate: (d) {
                if ((d.focalPointDelta.distance > 2 || d.scale != 1) && widget.followId != null) {
                  widget.onUserMove?.call();
                }
                setState(() {
                  _scale = (_startScale * d.scale).clamp(1.0, 8.0);
                  _tx = d.localFocalPoint.dx - _scale * _focalBase.dx;
                  _ty = d.localFocalPoint.dy - _scale * _focalBase.dy;
                });
              },
              onScaleEnd: (_) => setState(() => _interacting = false),
              child: AnimatedBuilder(
                animation: _clock,
                builder: (context, _) {
                  _followTick();
                  final geo = _geo != null && _geo!.size == _size && _geo!.insets == widget.insets
                      ? _geo!
                      : (_geo = _BaseGeo(_size, widget.insets, _oblasts, _raions));
                  _renderBase(geo, MediaQuery.devicePixelRatioOf(context));
                  final bv = _baseView;
                  return CustomPaint(
                  size: Size.infinite,
                  painter: _MapPainter(
                    figs: _figs,
                    targets: widget.targets,
                    home: widget.home,
                    scale: _scale,
                    tx: _tx,
                    ty: _ty,
                    pulse: _anim.value,
                    nowMs: DateTime.now().millisecondsSinceEpoch,
                    textDir: Directionality.of(context),
                    oblasts: _oblasts,
                    raions: _raions,
                    audibilityKm:
                        widget.showAudibility ? widget.audibilityKm : 0,
                    oblastLevels: widget.oblastLevels,
                    raionLevels: widget.raionLevels,
                    oblastWhole: widget.oblastWhole,
                    insets: widget.insets,
                    dimTargets: widget.dimTargets,
                    selectedId: widget.selectedId,
                    labels: _labels,
                    base: _baseImg,
                    baseView: bv,
                    labelsValid: bv != null && bv.s == _scale && bv.tx == _tx && bv.ty == _ty,
                    sat: widget.satellite ? SatTiles.instance : null,
                    dpr: MediaQuery.devicePixelRatioOf(context),
                    smartPlaces: widget.smartPlaces,
                    dangerZones: widget.dangerZones,
                  ),
                  );
                },
              ),
            ),
            ),
            if (widget.showControls)
            Positioned(
              right: 12,
              top: 12,
              child: Column(
                children: [
                  _zoomButton(Icons.add, () =>
                      _zoomAt(_size.center(Offset.zero), 1.3)),
                  const SizedBox(height: 8),
                  _zoomButton(Icons.remove, () =>
                      _zoomAt(_size.center(Offset.zero), 1 / 1.3)),
                  const SizedBox(height: 8),
                  _zoomButton(Icons.center_focus_strong_rounded, () {
                    setState(() {
                      _focused = false;
                      _autoFocus(_size);
                      _focused = true;
                    });
                  }),
                ],
              ),
            ),
            if (widget.showLegend)
              const Positioned(left: 12, bottom: 12, child: _Legend()),
            if (widget.satellite)
              Positioned(
                right: 6,
                bottom: widget.insets.bottom + 2,
                child: IgnorePointer(
                  child: Text(SatTiles.attribution,
                      style: TextStyle(fontSize: 9, color: Colors.white.withValues(alpha: 0.75),
                          shadows: const [Shadow(blurRadius: 2, color: Colors.black)])),
                ),
              ),
          ],
        );
      },
    );
  }

  Widget _zoomButton(IconData icon, VoidCallback onTap) {
    return Material(
      color: AppColors.surface2,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(10),
        side: BorderSide(color: AppColors.border),
      ),
      child: InkWell(
        borderRadius: BorderRadius.circular(9),
        onTap: onTap,
        child: SizedBox(
          width: 34,
          height: 34,
          child: Icon(icon, color: AppColors.primaryDark, size: 18),
        ),
      ),
    );
  }
}

class _FigPathPart {
  final Path path;
  final Color? overrideColor; // null → use category colour
  final bool body;
  _FigPathPart(this.path, this.overrideColor, this.body);
}

class _Oblast {
  final String name;
  final List<List<Offset>> rings; // [outer, holes...] in (lon,lat)
  _Oblast(this.name, this.rings);
}

class _Fit {
  final double s, pw, ph, oX, oY;
  _Fit({required this.s, required this.pw, required this.ph, required this.oX, required this.oY});

  /// lon/lat → base (pre-zoom) pixel space.
  Offset project(double lon, double lat) => Offset(
        oX + ((lon - _lon0) / _lonSpan) * pw,
        oY + ((_lat1 - lat) / _latSpan) * ph,
      );

  /// Base pixel → (lon, lat) as Offset(dx: lon, dy: lat).
  Offset unproject(Offset b) => Offset(
        _lon0 + (b.dx - oX) / pw * _lonSpan,
        _lat1 - (b.dy - oY) / ph * _latSpan,
      );
}

class _MapPainter extends CustomPainter {
  _MapPainter({
    required this.figs,
    required this.targets,
    required this.home,
    required this.scale,
    required this.tx,
    required this.ty,
    required this.pulse,
    required this.nowMs,
    required this.textDir,
    required this.oblasts,
    required this.raions,
    required this.audibilityKm,
    required this.oblastLevels,
    required this.raionLevels,
    required this.oblastWhole,
    this.insets = EdgeInsets.zero,
    this.dimTargets = false,
    this.selectedId,
    required this.labels,
    this.base,
    this.baseView,
    this.labelsValid = false,
    this.sat,
    this.dpr = 2,
    this.smartPlaces = const [],
    this.dangerZones = true,
  });

  final bool dangerZones;
  final SatTiles? sat;
  final double dpr;
  final List<({double lat, double lon, String name, double radiusKm})> smartPlaces;
  final _LabelSink labels;
  final ui.Image? base;
  final ({double s, double tx, double ty})? baseView;
  final bool labelsValid; // the image shows exactly this view → its label boxes match
  final String? selectedId;
  final EdgeInsets insets;
  final bool dimTargets;

  final Map<String, List<_FigPathPart>> figs;
  final List<MapTarget> targets;
  final ({double lat, double lon}) home;
  final double scale, tx, ty, pulse;
  final int nowMs;
  final TextDirection textDir;
  final List<_Oblast> oblasts;
  final List<_Oblast> raions;
  final double audibilityKm;
  final Map<String, String> oblastLevels;
  final Map<String, String> raionLevels;
  final Map<String, String> oblastWhole;


  Offset _toScreen(Offset base) => Offset(tx + scale * base.dx, ty + scale * base.dy);

  /// Apostrophe normalization (feed uses U+0027, geometry uses U+2019) so raion
  /// names match between the alert feed and the polygons.
  static String _napo(String s) => s
      .replaceAll('’', "'")
      .replaceAll('ʼ', "'")
      .replaceAll('`', "'");

  static Offset _moveKm(double lon, double lat, double brgDeg, double dkm) {
    const rad = math.pi / 180;
    final la = lat * rad;
    return Offset(
      lon + (dkm * math.sin(brgDeg * rad)) / (111 * math.cos(la)),
      lat + (dkm * math.cos(brgDeg * rad)) / 111,
    );
  }

  MapCity? _nearestCity(double lon, double lat) {
    MapCity? best;
    double bd = 1e9;
    for (final c in kCities) {
      if (isLatinName(c.name)) continue;
      final dx = (c.lon - lon) * 71, dy = (c.lat - lat) * 111;
      final d = math.sqrt(dx * dx + dy * dy);
      if (d < bd) {
        bd = d;
        best = c;
      }
    }
    return bd <= 28 ? best : null;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final fit = _fit(size);
    // Pixels-per-unit for the target silhouettes (fig coords are ~±10 units,
    // so a shahed ≈ 19 units × figScale). Fixed on-screen size, independent of
    // zoom; a touch larger on wide desktop windows.
    final ppu = (size.width / 420).clamp(2.0, 3.4);

    // The static map (land, alarms, borders, cities): a cached image from _BasePainter,
    // moved / scaled to the current view (new view = old view × k + shift).
    if (sat != null) _drawSat(canvas, size, fit);
    final img = base, bv = baseView;
    if (img != null && bv != null) {
      final k = scale / bv.s;
      canvas.save();
      canvas.translate(tx - k * bv.tx, ty - k * bv.ty);
      canvas.scale(k);
      canvas.drawImageRect(
          img,
          Rect.fromLTWH(0, 0, img.width.toDouble(), img.height.toDouble()),
          Offset.zero & size,
          Paint()..filterQuality = FilterQuality.low);
      canvas.restore();
    }
    // --- 🔴 «Our» smart alarm: red spots where it is dangerous NOW (better not to go there) ---
    if (dangerZones && !dimTargets) _drawDanger(canvas, size, fit);
    // --- 🔴 «Our» smart alarm at the user's places: pulsing red marker + alarm radius ---
    for (final pl in smartPlaces) {
      const red = Color(0xFFFF3B30);
      final c = _toScreen(fit.project(pl.lon, pl.lat));
      final e = _toScreen(fit.project(pl.lon, pl.lat + pl.radiusKm / 111));
      final rr = (c - e).distance;
      canvas.drawCircle(c, rr, Paint()..color = red.withValues(alpha: 0.08));
      canvas.drawCircle(
          c,
          rr,
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 1.6
            ..color = red.withValues(alpha: 0.75));
      canvas.drawCircle(c, 9 + 16 * pulse, Paint()..color = red.withValues(alpha: (1 - pulse) * 0.5));
      canvas.drawCircle(c, 7, Paint()..color = red);
      canvas.drawCircle(
          c,
          7,
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 2
            ..color = Colors.white);
      _drawText(canvas, 'Наша тривога · ${pl.name}', c + const Offset(0, -14), 10, Colors.white,
          center: true, stroke: true);
    }
    // --- Hot-zone glow under target clusters (radial gradient: a blur per target per frame was heavy) ---
    if (!dimTargets) {
      for (final t in targets) {
        if (t.id.startsWith('plane:')) continue; // літак-носій над РФ / морем — не «гаряча зона»
        // Де мітка зараз: «на Харків» ще не над Харковом.
        final hm = motionOf(t, nowMs, frozen: dimTargets);
        final p = _toScreen(fit.project(hm.lon, hm.lat));
        final r = 34 + 5.0 * t.amount;
        canvas.drawCircle(
            p,
            r,
            Paint()
              ..shader = RadialGradient(colors: [
                const Color(0xFFFF3B30).withValues(alpha: 0.16),
                const Color(0xFFFF3B30).withValues(alpha: 0),
              ]).createShader(Rect.fromCircle(center: p, radius: r)));
      }
    }

    // --- Audibility radius around home ("what we can hear") ---
    if (audibilityKm > 0) {
      final hpc = _toScreen(fit.project(home.lon, home.lat));
      final edge =
          _toScreen(fit.project(home.lon, home.lat + audibilityKm / 111));
      final rPx = (hpc - edge).distance;
      canvas.drawCircle(
          hpc,
          rPx,
          Paint()
            ..style = PaintingStyle.fill
            ..color = const Color(0xFF3B9EFF).withValues(alpha: 0.08));
      canvas.drawCircle(
          hpc,
          rPx,
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 1.4
            ..color = const Color(0xFF3B9EFF).withValues(alpha: 0.55));
      _text(canvas, '~${audibilityKm.round()} км чутно',
          hpc + Offset(0, -rPx - 5), 9.5, AppColors.primaryDark,
          center: true, stroke: true);
    }

    // --- Home marker (pulsing) ---
    final hp = _toScreen(fit.project(home.lon, home.lat));
    final ringR = 7 + 3 * math.sin(pulse * 2 * math.pi).abs();
    canvas.drawCircle(
        hp,
        ringR,
        Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = 1.6
          ..color = const Color(0xFF5AA9FF).withValues(alpha: 1 - pulse * 0.6));
    canvas.drawCircle(hp, 3.2, Paint()..color = const Color(0xFF5AA9FF));

    // --- Targets: compact badges (dark disc + coloured ring + silhouette) ---
    // A stale snapshot is drawn faded and frozen (no dead-reckoning).
    if (dimTargets) {
      canvas.saveLayer(Offset.zero & size,
          Paint()..color = Colors.white.withValues(alpha: 0.4));
    }
    final badgeR = (ppu * 4.6).clamp(10.0, 15.0);
    final iconBoxes = <Rect>[];
    for (final t in targets) {
      final key = iconKey(t.cat, t.label); // reactive shahed has its own silhouette
      final cat = figs.containsKey(key) ? key : figs.containsKey(t.cat) ? t.cat : 'other';
      final color = threatColor(t.cat, t.label);
      // Where it is now: flight From→To (ballistic/КАБ), launch ring, or
      // dead-reckoning along the heading — all at the weapon's real speed.
      final mo = motionOf(t, nowMs, frozen: dimTargets);
      // Course line only for a REAL course (seen moving), never the «inland» guess.
      final known = t.headingKnown && t.heading != null && !t.down && !mo.isFlight && !mo.launch;
      final spd = speedKmPerMin(t);
      final double lon = mo.lon, lat = mo.lat;
      final scr = _toScreen(fit.project(lon, lat));

      if (mo.launch) {
        // Launch, target unknown: ring of how far it could have flown by now.
        final edge = _toScreen(fit.project(lon, lat + mo.reachKm / 111));
        final rPx = (scr - edge).distance;
        if (rPx > 2) {
          canvas.drawCircle(scr, rPx, Paint()..color = color.withValues(alpha: 0.06));
          _dashedCircle(canvas, scr, rPx,
              Paint()
                ..style = PaintingStyle.stroke
                ..strokeWidth = 1.4
                ..color = color.withValues(alpha: 0.7));
        }
        _text(canvas, 'пуск: ${t.fromName}', scr + Offset(0, badgeR + 14), 10.5,
            color, center: true, stroke: true, bold: true);
      }

      // ✈ Aviation zone: KAB range circle (purple) / aviation (yellow) on the ground.
      if (t.areaKm > 0) {
        final kab = t.label.contains('КАБ');
        final zc = kab ? kThreatColors['kab']! : color;
        final ctr = _toScreen(fit.project(t.lon, t.lat));
        final rPx = (ctr - _toScreen(fit.project(t.lon, t.lat + t.areaKm / 111))).distance;
        canvas.drawCircle(
            ctr,
            rPx,
            Paint()
              ..shader = RadialGradient(colors: [zc.withValues(alpha: 0.18), zc.withValues(alpha: 0.04)])
                  .createShader(Rect.fromCircle(center: ctr, radius: rPx)));
        _dashedCircle(
            canvas,
            ctr,
            rPx,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.4
              ..color = zc.withValues(alpha: 0.8));
        _text(canvas, kab ? 'загроза КАБ' : 'авіація', ctr + Offset(0, rPx + 10), 10.5, zc,
            center: true, stroke: true, bold: true);
      }

      if (mo.isFlight) {
        final a = _toScreen(fit.project(t.from![1], t.from![0]));
        final b = _toScreen(fit.project(t.to![1], t.to![0]));
        // Whole route (dashed), the part already flown (solid), the aim point.
        if (t.cat == 'kab') {
          // KAB: the arc it glides along — ahead dashed, flown solid.
          Offset at(double u) { final q = kabPoint(t, u); return _toScreen(fit.project(q.lon, q.lat)); }
          final p = mo.progress!;
          final ahead = [for (var k = 0; k <= 24; k++) at(p + (1 - p) * k / 24)];
          for (var k = 0; k < 24; k += 2) {
            canvas.drawLine(ahead[k], ahead[k + 1], Paint()..color = color.withValues(alpha: 0.45)..strokeWidth = 1.2..strokeCap = StrokeCap.round);
          }
          final flown = Path()..moveTo(a.dx, a.dy);
          for (var k = 1; k <= 24; k++) { final q = at(p * k / 24); flown.lineTo(q.dx, q.dy); }
          canvas.drawPath(flown, Paint()..style = PaintingStyle.stroke..color = color.withValues(alpha: 0.85)..strokeWidth = 2..strokeCap = StrokeCap.round);
        } else {
          _dashedLine(canvas, a, b,
              Paint()
                ..color = color.withValues(alpha: 0.45)
                ..strokeWidth = 1.2
                ..strokeCap = StrokeCap.round);
          canvas.drawLine(
              a,
              scr,
              Paint()
                ..color = color.withValues(alpha: 0.85)
                ..strokeWidth = 2
                ..strokeCap = StrokeCap.round);
        }
        canvas.drawCircle(a, 3, Paint()..color = color.withValues(alpha: 0.7));
        final aim = 7 + 5 * (math.sin(pulse * 2 * math.pi).abs());
        canvas.drawCircle(
            b,
            mo.landed ? 14 + 22 * pulse : aim,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.6
              ..color = (mo.landed ? const Color(0xFFFF453A) : color)
                  .withValues(alpha: mo.landed ? 1 - pulse : 0.9));
        canvas.drawLine(b - const Offset(5, 0), b + const Offset(5, 0), Paint()..color = color..strokeWidth = 1.2);
        canvas.drawLine(b - const Offset(0, 5), b + const Offset(0, 5), Paint()..color = color..strokeWidth = 1.2);
        if (!mo.landed && mo.flightMin != null) {
          final left = (mo.flightMin! * (1 - mo.progress!)).clamp(0, 99);
          _text(canvas, left < 1 ? '<1 хв' : '${left.round()} хв', scr + Offset(badgeR + 4, -badgeR),
              11, color, stroke: true, bold: true);
        }
      }

      // Silence: where it may be by now (it doesn't fly straight) — a faint ring.
      if (mo.uncertKm > 0) {
        final edge = _toScreen(fit.project(lon, lat + mo.uncertKm / 111));
        final rPx = (scr - edge).distance;
        if (rPx > badgeR + 4) {
          canvas.drawCircle(scr, rPx, Paint()..color = color.withValues(alpha: 0.05));
          _dashedCircle(canvas, scr, rPx,
              Paint()
                ..style = PaintingStyle.stroke
                ..strokeWidth = 1
                ..color = color.withValues(alpha: 0.35));
        }
      }

      // Where it is expected to go: launch groups always, the picked target too.
      if (t.route.length >= 2 && (t.forecast || t.toPlace || t.id == selectedId) && !dimTargets) {
        final ahead = routeAhead(t.route, lat, lon);
        for (var i = 1; i < ahead.length; i++) {
          _dashedLine(
              canvas,
              _toScreen(fit.project(ahead[i - 1][1], ahead[i - 1][0])),
              _toScreen(fit.project(ahead[i][1], ahead[i][0])),
              Paint()
                ..color = color.withValues(alpha: t.forecast ? 0.35 : 0.55)
                ..strokeWidth = 1.2
                ..strokeCap = StrokeCap.round);
        }
      }

      // Trail.
      if (t.trail.length > 1) {
        final path = Path();
        for (var i = 0; i < t.trail.length; i++) {
          final s = _toScreen(fit.project(t.trail[i][1], t.trail[i][0]));
          i == 0 ? path.moveTo(s.dx, s.dy) : path.lineTo(s.dx, s.dy);
        }
        canvas.drawPath(
            path,
            Paint()
              ..style = PaintingStyle.stroke
              ..strokeWidth = 1.4
              ..strokeCap = StrokeCap.round
              ..color = color.withValues(alpha: 0.4));
      }

      // Course prediction: dashed line to where it's heading (+ city when zoomed).
      // Never past the all-clear border / out of Ukraine.
      final lead = known && spd > 0 && !dimTargets
          ? allowedLeadKm(lat, lon, t.heading!, math.min(55.0, spd * 10))
          : 0.0;
      if (lead >= 3) {
        final pd = _moveKm(lon, lat, t.heading!, lead);
        final ps = _toScreen(fit.project(pd.dx, pd.dy));
        _dashedLine(canvas, scr, ps,
            Paint()
              ..color = color.withValues(alpha: 0.6)
              ..strokeWidth = 1.3
              ..strokeCap = StrokeCap.round);
        canvas.drawCircle(ps, 2.6, Paint()..color = color.withValues(alpha: 0.8));
        if (scale >= 1.6) {
          final nc = _nearestCity(pd.dx, pd.dy);
          if (nc != null) {
            _text(canvas, '→ ${nc.name}?', ps + const Offset(7, -8), 10.5,
                color, stroke: true, bold: true);
          }
        }
      }

      // Badge — faded once nothing new was heard for a while.
      final faded = mo.quietMin >= 6 || t.down || t.forecast;
      // Zoomed in: a group «×3» becomes 3 icons in a wedge along the course.
      final spread = t.amount > 1 && scale >= kSpreadScale;
      final wing = spread
          ? groupFormation(math.min(t.amount, kSpreadMax), mo.heading, badgeR * 2.1)
          : const [Offset.zero];
      final bounds = wing.fold<Rect>(Rect.fromCircle(center: scr, radius: badgeR + 8),
          (r, o) => r.expandToInclude(Rect.fromCircle(center: scr + o, radius: badgeR + 8)));
      if (faded) canvas.saveLayer(bounds, Paint()..color = Colors.white.withValues(alpha: 0.5));
      // No disc / ring — just the silhouette with a glow (Mike: «просто красиві іконки»).
      final picked = selectedId != null && t.id == selectedId;
      final near = (kRank[t.stage] ?? 0) >= 3 && !dimTargets;
      // Wingmen first (slightly smaller), the lead on top.
      for (var i = wing.length - 1; i >= 0; i--) {
        _drawIcon(canvas, scr + wing[i], mo.heading, cat, color, badgeR / 7.8 * (i == 0 ? 1 : 0.86),
            glow: picked ? AppColors.highlight : near ? const Color(0xFFFF453A) : color,
            glowStrength: picked ? 1.0 : near ? 0.55 + 0.45 * pulse : 0.55);
        iconBoxes.add(Rect.fromCircle(center: scr + wing[i], radius: badgeR * 1.4));
      }
      if (faded) canvas.restore();
      if (t.forecast) {
        _text(canvas, 'прогноз', scr + Offset(0, badgeR + 11), 9.5, color.withValues(alpha: 0.85),
            center: true, stroke: true, bold: true);
      }
      if (t.down) {
        _text(canvas, t.altNote.isEmpty ? 'падає' : t.altNote, scr + Offset(0, badgeR + 12), 10.5,
            const Color(0xFFFF6B5E), center: true, stroke: true, bold: true);
      }

      // ×N cluster label above the badge (when not spread out, or more than we draw).
      if (t.amount > 1 && (!spread || t.amount > kSpreadMax)) {
        _text(canvas, '×${t.amount}', scr + Offset(0, -badgeR - 2), 12.5,
            AppColors.textPrimary, center: true, stroke: true, bold: true);
      }
      // Place label when zoomed in.
      if (scale >= 2.2 && t.place.isNotEmpty) {
        final alt = altitudeShort(t);
        _text(canvas, alt.isEmpty ? t.place : '${t.place} · $alt', scr + Offset(badgeR + 4, 0), 10.5,
            AppColors.textPrimary, stroke: true, bold: true);
      }
    }
    if (dimTargets) canvas.restore();
    for (final (name, at, fs, color, box) in labelsValid ? labels.items : const <(String, Offset, double, Color, Rect)>[]) {
      if (iconBoxes.any((b) => b.overlaps(box))) {
        _text(canvas, name, at, fs, color, center: true, stroke: true);
      }
    }
  }

  _Fit _fit(Size size) => _geoFit(size, insets);

  /// How far around a target it is dangerous (km): ballistics hit hard and fast, a drone less so.
  static double _dangerKm(MapTarget t) => switch (iconKey(t.cat, t.label)) {
        'balist' => 20,
        'missile' || 'banderol' => 15,
        'shahed_jet' => 12,
        'kab' => 10,
        'fpv' => 5,
        _ => 10,
      };

  /// 🔴 Danger spots: around each live target and ~4 min ahead along its course, drawn in one
  /// layer so overlapping spots don't get darker — one red «stain» where our alarm shouts.
  void _drawDanger(Canvas canvas, Size size, _Fit fit) {
    final live = [
      for (final t in targets)
        if (!t.down && !t.launch && !t.forecast && !t.approx && t.areaKm <= 0 && iconKey(t.cat, t.label) != 'avia') t,
    ];
    if (live.isEmpty) return;
    const red = Color(0xFFFF3B30);
    canvas.saveLayer(Offset.zero & size, Paint()..color = red.withValues(alpha: 0.42));
    final fill = Paint()..color = red;
    for (final t in live) {
      final m = motionOf(t, nowMs);
      final c = _toScreen(fit.project(m.lon, m.lat));
      final e = _toScreen(fit.project(m.lon, m.lat + 1 / 111));
      final r = math.max(16.0, _dangerKm(t) * (c - e).distance); // видно й на всю країну
      canvas.drawCircle(c, r, fill);
      if (m.landed || m.orbiting) continue;
      final ah = motionOf(t, nowMs + 4 * 60000);
      final a = _toScreen(fit.project(ah.lon, ah.lat));
      if ((a - c).distance > r * 0.3) {
        canvas.drawLine(
            c,
            a,
            Paint()
              ..color = red
              ..strokeWidth = 2 * r * 0.8
              ..strokeCap = StrokeCap.round);
      }
    }
    canvas.restore();
  }

  /// 🛰 Satellite tiles for the visible area (Web Mercator tiles placed by their corners —
  /// within one tile the difference to our lon/lat projection is negligible). Missing
  /// tiles fall back to a cached parent tile, so the picture never goes blank while zooming.
  void _drawSat(Canvas canvas, Size size, _Fit fit) {
    final t = sat!;
    Offset inv(Offset scr) => fit.unproject(Offset((scr.dx - tx) / scale, (scr.dy - ty) / scale));
    final a = inv(Offset.zero), b = inv(Offset(size.width, size.height));
    final lonW = math.max(-180.0, math.min(a.dx, b.dx)), lonE = math.min(180.0, math.max(a.dx, b.dx));
    final latN = math.min(85.0, math.max(a.dy, b.dy)), latS = math.max(-85.0, math.min(a.dy, b.dy));
    if (lonE <= lonW || latN <= latS) return;
    final pxPerDeg = size.width / (lonE - lonW);
    var z = (math.log(pxPerDeg * 360 * dpr / 256 / 1.15) / math.ln2).round().clamp(4, 15);
    int x0, x1, y0, y1;
    while (true) {
      x0 = SatTiles.xOf(lonW, z);
      x1 = SatTiles.xOf(lonE, z);
      y0 = SatTiles.yOf(latN, z);
      y1 = SatTiles.yOf(latS, z);
      if ((x1 - x0 + 1) * (y1 - y0 + 1) <= 64 || z <= 4) break;
      z--;
    }
    final wanted = <String>{};
    final paint = Paint()..filterQuality = FilterQuality.low;
    for (var x = x0; x <= x1; x++) {
      for (var y = y0; y <= y1; y++) {
        final p1 = _toScreen(fit.project(SatTiles.lonOf(x, z), SatTiles.latOf(y, z)));
        final p2 = _toScreen(fit.project(SatTiles.lonOf(x + 1, z), SatTiles.latOf(y + 1, z)));
        final dst = Rect.fromPoints(p1, p2).inflate(0.4);
        wanted.add('$z/$x/$y');
        final img = t.tile(z, x, y);
        if (img != null) {
          canvas.drawImageRect(img, const Rect.fromLTWH(0, 0, 256, 256), dst, paint);
          continue;
        }
        for (var d = 1; d <= 4 && z - d >= 0; d++) {
          final pz = z - d, px = x >> d, py = y >> d;
          final pi = t.peek(pz, px, py);
          if (pi == null) continue;
          final cell = 256.0 / (1 << d);
          final src = Rect.fromLTWH((x - (px << d)) * cell, (y - (py << d)) * cell, cell, cell);
          canvas.drawImageRect(pi, src, dst, paint);
          break;
        }
      }
    }
    t.trimQueue(wanted);
  }

  /// A target as a glowing icon: soft halo in [glow], a dark outline for contrast on
  /// any map colour, then the silhouette with a light-nose gradient and its details.
  void _drawIcon(Canvas canvas, Offset at, double headingDeg, String cat, Color color, double ppu,
      {required Color glow, double glowStrength = 0.55}) {
    final parts = figs[cat]!;
    final k = figScale(cat) * ppu;
    canvas.save();
    canvas.translate(at.dx, at.dy);
    canvas.rotate(headingDeg * math.pi / 180);
    canvas.scale(k);
    final halo = Paint()
      ..shader = RadialGradient(colors: [
        glow.withValues(alpha: 0.55 * glowStrength),
        glow.withValues(alpha: 0),
      ]).createShader(Rect.fromCircle(center: Offset.zero, radius: 15));
    final outline = Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 2.2 / k
      ..strokeJoin = StrokeJoin.round
      ..color = const Color(0xE60A0F19);
    final fill = Paint()
      ..shader = LinearGradient(
        begin: Alignment.topCenter,
        end: Alignment.bottomCenter,
        colors: [Color.lerp(color, Colors.white, 0.45)!, color, Color.lerp(color, Colors.black, 0.15)!],
        stops: const [0, 0.45, 1],
      ).createShader(const Rect.fromLTRB(-11, -12, 11, 11));
    canvas.drawCircle(Offset.zero, 15, halo);
    for (final p in parts.where((p) => p.body)) {
      canvas.drawPath(p.path, outline);
    }
    for (final p in parts) {
      canvas.drawPath(p.path, p.body ? fill : (Paint()..color = p.overrideColor ?? color));
    }
    canvas.restore();
  }

  void _dashedCircle(Canvas canvas, Offset c, double r, Paint paint) {
    const n = 64;
    for (var i = 0; i < n; i += 2) {
      canvas.drawArc(Rect.fromCircle(center: c, radius: r), i * 2 * math.pi / n,
          2 * math.pi / n, false, paint);
    }
  }

  void _dashedLine(Canvas canvas, Offset a, Offset b, Paint paint) {
    const dash = 5.0, gap = 4.0;
    final total = (b - a).distance;
    if (total == 0) return;
    final dir = (b - a) / total;
    double d = 0;
    while (d < total) {
      final start = a + dir * d;
      final end = a + dir * math.min(d + dash, total);
      canvas.drawLine(start, end, paint);
      d += dash + gap;
    }
  }

  void _text(Canvas canvas, String s, Offset at, double size, Color color,
          {bool center = false, bool stroke = false, bool bold = false}) =>
      _drawText(canvas, s, at, size, color, center: center, stroke: stroke, bold: bold);

  @override
  bool shouldRepaint(_MapPainter old) => true;
}

class _Legend extends StatelessWidget {
  const _Legend();

  @override
  Widget build(BuildContext context) {
    const items = [
      ('Шахед', Color(0xFFFFE14D)),
      ('Крилата', Color(0xFFFF7A3C)),
      ('Балістика', Color(0xFFFF3B30)),
      ('КАБ', Color(0xFFC77DFF)),
      ('Авіація', Color(0xFF7DD3FC)),
    ];
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 8),
      decoration: BoxDecoration(
        color: AppColors.surface.withValues(alpha: 0.92),
        borderRadius: BorderRadius.circular(10),
        border: Border.all(color: AppColors.border),
      ),
      child: Wrap(
        spacing: 12,
        runSpacing: 4,
        children: [
          for (final it in items)
            Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                Container(
                  width: 9,
                  height: 9,
                  decoration: BoxDecoration(
                    color: it.$2,
                    borderRadius: BorderRadius.circular(2),
                  ),
                ),
                const SizedBox(width: 5),
                Text(it.$1,
                    style: TextStyle(
                        color: AppColors.textSecondary,
                        fontSize: 11,
                        fontWeight: FontWeight.w600)),
              ],
            ),
        ],
      ),
    );
  }
}

/// From this zoom on, a group of N targets is drawn as N icons.
const double kSpreadScale = 1.8;

/// At most this many icons per group (more → ×N label stays).
const int kSpreadMax = 12;

/// Screen offsets of [n] icons in a wedge (like a flight): the lead at the
/// origin, wingmen alternating left/right behind it along [headingDeg]
/// (compass degrees, 0 = north = up). [gap] — distance between neighbours.
List<Offset> groupFormation(int n, double headingDeg, double gap) {
  final h = headingDeg * math.pi / 180;
  final back = Offset(-math.sin(h), math.cos(h)); // opposite to the course
  final side = Offset(math.cos(h), math.sin(h)); // to the right of the course
  return [
    for (var i = 0; i < n; i++)
      if (i == 0)
        Offset.zero
      else
        back * (((i + 1) ~/ 2) * gap * 0.8) + side * ((i.isOdd ? -1 : 1) * ((i + 1) ~/ 2) * gap * 0.72),
  ];
}
