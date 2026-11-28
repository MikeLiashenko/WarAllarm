import 'dart:async';
import 'dart:collection';
import 'dart:io';
import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:http/http.dart' as http;
import 'package:path_provider/path_provider.dart';

/// 🛰 Satellite imagery tiles (Esri World Imagery, Web Mercator z/x/y) for the map's
/// «Супутник» mode: memory LRU + disk cache, a few parallel downloads, and a
/// notification when a tile arrives so the map repaints.
class SatTiles extends ChangeNotifier {
  SatTiles._();
  static final SatTiles instance = SatTiles._();

  static const attribution = 'Супутник © Esri, Maxar, Earthstar Geographics';
  static String _url(int z, int x, int y) =>
      'https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/$z/$y/$x';

  final _mem = <String, ui.Image>{}; // insertion-ordered: LRU by re-inserting
  final _loading = <String>{};
  final _failed = <String, DateTime>{};
  final _queue = Queue<(int, int, int)>();
  int _active = 0;
  Directory? _dir;
  final http.Client _client = http.Client();
  Timer? _notify;

  static const _memMax = 220;
  static const _parallel = 6;

  /// The decoded tile, or null (then it is queued for download).
  ui.Image? tile(int z, int x, int y) {
    final k = '$z/$x/$y';
    final img = _mem.remove(k);
    if (img != null) {
      _mem[k] = img; // most recently used → end
      return img;
    }
    if (_loading.contains(k)) return null;
    final f = _failed[k];
    if (f != null && DateTime.now().difference(f) < const Duration(minutes: 2)) return null;
    _loading.add(k);
    _queue.add((z, x, y));
    _pump();
    return null;
  }

  /// The tile if it is already in memory (no download).
  ui.Image? peek(int z, int x, int y) => _mem['$z/$x/$y'];

  /// Drop queued (not yet started) downloads — the view moved on.
  void trimQueue(Set<String> wanted) {
    _queue.removeWhere((t) {
      final k = '${t.$1}/${t.$2}/${t.$3}';
      if (wanted.contains(k)) return false;
      _loading.remove(k);
      return true;
    });
  }

  void _pump() {
    while (_active < _parallel && _queue.isNotEmpty) {
      final (z, x, y) = _queue.removeFirst();
      _active++;
      _load(z, x, y).whenComplete(() {
        _active--;
        _pump();
      });
    }
  }

  Future<void> _load(int z, int x, int y) async {
    final k = '$z/$x/$y';
    try {
      Uint8List? bytes;
      File? f;
      if (!kIsWeb) {
        _dir ??= Directory('${(await getTemporaryDirectory()).path}/sat');
        if (!await _dir!.exists()) await _dir!.create(recursive: true);
        f = File('${_dir!.path}/${z}_${x}_$y.jpg');
        if (await f.exists()) bytes = await f.readAsBytes();
      }
      if (bytes == null) {
        final r = await _client
            .get(Uri.parse(_url(z, x, y)), headers: const {'User-Agent': 'WarAlarm-app'})
            .timeout(const Duration(seconds: 20));
        if (r.statusCode != 200 || r.bodyBytes.isEmpty) throw Exception('tile ${r.statusCode}');
        bytes = r.bodyBytes;
        if (f != null) unawaited(f.writeAsBytes(bytes).then((_) {}, onError: (_) {}));
      }
      final codec = await ui.instantiateImageCodec(bytes);
      final frame = await codec.getNextFrame();
      _mem[k] = frame.image;
      while (_mem.length > _memMax) {
        final old = _mem.keys.first;
        _mem.remove(old)?.dispose();
      }
      _failed.remove(k);
      // Many tiles land at once — repaint at most ~6×/s.
      _notify ??= Timer(const Duration(milliseconds: 160), () {
        _notify = null;
        notifyListeners();
      });
    } catch (_) {
      _failed[k] = DateTime.now();
    } finally {
      _loading.remove(k);
    }
  }

  // ── Web Mercator tile math ───────────────────────────────────────────────
  static double lonOf(int x, int z) => x / (1 << z) * 360.0 - 180.0;
  static double latOf(int y, int z) {
    final n = math.pi * (1 - 2 * y / (1 << z));
    return math.atan((math.exp(n) - math.exp(-n)) / 2) * 180 / math.pi;
  }

  static int xOf(double lon, int z) => ((lon + 180) / 360 * (1 << z)).floor().clamp(0, (1 << z) - 1);
  static int yOf(double lat, int z) {
    final r = lat.clamp(-85.0, 85.0) * math.pi / 180;
    final y = (1 - math.log(math.tan(r) + 1 / math.cos(r)) / math.pi) / 2 * (1 << z);
    return y.floor().clamp(0, (1 << z) - 1);
  }
}
