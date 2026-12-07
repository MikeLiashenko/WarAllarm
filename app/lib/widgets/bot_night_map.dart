import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:provider/provider.dart';
import 'package:share_plus/share_plus.dart';

import '../screens/analytics_screen.dart' show ChartCard;
import '../services/rtdb_service.dart';
import '../theme/app_colors.dart';

/// 🗺 Карта як у бота — та сама картинка, що бот публікує вранці (треки, пуски, вибухи, звіт ПС ЗСУ),
/// за БУДЬ-ЯКИЙ вибраний період (до 31 дня). Малює сервер: застосунок сам кладе запит
/// `nightMaps/req/<f_t>`, сервер збирає карту (до 3 діб — з історії каналів, довше — з журналу
/// постів) і кладе `nightMaps/img/<f_t>` (JPEG base64 + підпис).
class BotNightMap extends StatefulWidget {
  const BotNightMap({super.key, required this.from, required this.to, required this.label});
  final DateTime from, to;
  final String label;

  /// Довше сервер не збирає (журнал постів зберігається обмежено).
  static const maxSpan = Duration(days: 31);

  @override
  State<BotNightMap> createState() => _BotNightMapState();
}

class _NightImg {
  final Uint8List jpg;
  final String cap;
  final DateTime built;
  _NightImg(this.jpg, this.cap, this.built);
}

/// Готові карти за сесію (щоб не тягнути ~300 КБ знову при перемиканні періодів).
final Map<String, _NightImg> _cache = {};

class _BotNightMapState extends State<BotNightMap> {
  _NightImg? _img;
  bool _loading = false, _waiting = false;
  String? _msg;
  Timer? _poll;
  String? _loadedId;
  DateTime? _askedAt;

  // Період «до зараз» (Доба, 3 дні, Тиждень, Ніч до 8:00) зсуваємо до кратного 10 хв — і кінець, і початок.
  // Раніше округлявся лише кінець, а початок («зараз − 24 год») мінявся щохвилини: щохвилини новий id,
  // сервер збирав карту, а застосунок уже чекав наступну — і карти не було видно (7.12).
  int get _shift {
    final t = widget.to.millisecondsSinceEpoch ~/ 60000;
    final now = DateTime.now().millisecondsSinceEpoch ~/ 60000;
    return (now - t).abs() < 2 ? t % 10 : 0;
  }

  int get _f {
    final f = widget.from.millisecondsSinceEpoch ~/ 60000;
    // Початок, прив'язаний до години (ніч з 18:00), не чіпаємо.
    return f % 60 == 0 ? f : f - _shift;
  }

  int get _t => widget.to.millisecondsSinceEpoch ~/ 60000 - _shift;

  String get _id => '${_f}_$_t';
  bool get _tooLong => widget.to.difference(widget.from) > BotNightMap.maxSpan;
  bool get _tooOld => widget.from.isBefore(DateTime.now().subtract(const Duration(days: 60)));
  /// Періоди, які вже замовили самі (автоматично) — щоб після помилки не замовляти по колу.
  static final Set<String> _asked = {};

  @override
  void initState() {
    super.initState();
    _check();
  }

  @override
  void didUpdateWidget(BotNightMap old) {
    super.didUpdateWidget(old);
    if (_id == _loadedId) return;
    // Той самий період «до зараз» лише посунувся на 10 хв — лишаємо готову карту (оновити — кнопкою),
    // а не стираємо її й не замовляємо нову кожні 10 хв.
    final rolled = _img != null &&
        old.to.difference(old.from) == widget.to.difference(widget.from) &&
        widget.to.difference(old.to).inMinutes.abs() <= 30;
    if (rolled && !_waiting) {
      _loadedId = _id;
      if (_cache[_id] case final c?) setState(() => _img = c);
      return;
    }
    _poll?.cancel();
    _waiting = false;
    _msg = null;
    _img = null;
    _check();
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  RtdbService get _db => context.read<RtdbService>();

  Future<void> _check() async {
    final id = _id;
    _loadedId = id;
    if (_tooLong || _tooOld) {
      setState(() {});
      return;
    }
    if (_cache[id] case final c?) {
      setState(() => _img = c);
      return;
    }
    setState(() => _loading = true);
    try {
      final v = await _db.getOnce('nightMaps/img/$id');
      if (!mounted || id != _id) return;
      if (v is Map && v['jpg'] is String) {
        final img = _NightImg(base64Decode(v['jpg'] as String), (v['cap'] ?? '').toString(),
            DateTime.fromMillisecondsSinceEpoch((v['ts'] as num?)?.toInt() ?? 0));
        _cache[id] = img;
        _img = img;
      } else {
        // Може, хтось уже замовив — підхоплюємо стан.
        final st = await _db.getOnce('nightMaps/st/$id');
        if (!mounted || id != _id) return;
        if (st is Map && (st['s'] == 'busy' || st['s'] == 'queued')) {
          _startPolling();
        } else if (_asked.add(id)) {
          // Карти ще немає — замовляємо самі, без кнопки.
          _loading = false;
          unawaited(_request());
          return;
        }
      }
    } catch (_) {
      _msg = 'Не вдалося перевірити карту — немає зв\'язку.';
    }
    if (mounted) setState(() => _loading = false);
  }

  Future<void> _request() async {
    setState(() {
      _waiting = true;
      _msg = 'Надсилаю запит…';
    });
    try {
      await _db.set('nightMaps/req/$_id', {
        'f': _f,
        't': _t,
        'ts': {'.sv': 'timestamp'},
      });
    } catch (_) {
      // Запит уже лежить (хтось замовив цей самий період) — просто чекаємо.
    }
    _askedAt = DateTime.now();
    _startPolling();
  }

  void _startPolling() {
    _poll?.cancel();
    _askedAt ??= DateTime.now();
    if (mounted) setState(() => _waiting = true);
    _poll = Timer.periodic(const Duration(seconds: 5), (_) => _tick());
  }

  Future<void> _tick() async {
    final id = _id;
    try {
      final st = await _db.getOnce('nightMaps/st/$id');
      if (!mounted || id != _id) return;
      final s = st is Map ? st['s']?.toString() : null;
      final m = st is Map ? (st['m'] ?? '').toString() : '';
      if (s == 'done') {
        _poll?.cancel();
        _waiting = false;
        _msg = null;
        _askedAt = null;
        await _check();
        return;
      }
      if (s == 'error') {
        _poll?.cancel();
        setState(() {
          _waiting = false;
          _askedAt = null;
          _msg = m.isEmpty ? 'Сервер не зміг зібрати карту.' : m;
        });
        return;
      }
      final waited = DateTime.now().difference(_askedAt ?? DateTime.now());
      if (waited > const Duration(minutes: 4)) {
        _poll?.cancel();
        setState(() {
          _waiting = false;
          _askedAt = null;
          _msg = 'Сервер не відповів — можливо, він зараз вимкнений. Спробуйте пізніше.';
        });
        return;
      }
      setState(() => _msg = switch (s) {
            'busy' => '${m.isEmpty ? 'Збираю карту…' : m} (${waited.inSeconds} с)',
            'queued' => 'У черзі${m.isEmpty ? '' : ' — $m'}…',
            _ => 'Чекаю на сервер… (${waited.inSeconds} с)',
          });
    } catch (_) {}
  }

  void _open(_NightImg img) {
    Navigator.of(context).push(MaterialPageRoute<void>(
      fullscreenDialog: true,
      builder: (ctx) => Scaffold(
        backgroundColor: Colors.black,
        appBar: AppBar(
          backgroundColor: Colors.black,
          foregroundColor: Colors.white,
          title: Text(widget.label, style: const TextStyle(fontSize: 16)),
          actions: [
            if (img.cap.isNotEmpty)
              IconButton(
                tooltip: 'Поділитися текстом',
                icon: const Icon(Icons.ios_share_rounded),
                onPressed: () => Share.share(img.cap),
              ),
          ],
        ),
        body: InteractiveViewer(
          maxScale: 6,
          child: Center(child: Image.memory(img.jpg, gaplessPlayback: true)),
        ),
      ),
    ));
  }

  @override
  Widget build(BuildContext context) {
    final img = _img;
    Widget body;
    if (_tooLong || _tooOld) {
      body = _hint(_tooLong
          ? 'Карта як у бота — за період до 31 дня. Оберіть коротший проміжок.'
          : 'Карта як у бота — лише за останні 2 місяці.');
    } else if (img != null) {
      body = Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        GestureDetector(
          onTap: () => _open(img),
          child: ClipRRect(
            borderRadius: BorderRadius.circular(12),
            child: Image.memory(img.jpg, fit: BoxFit.fitWidth, gaplessPlayback: true),
          ),
        ),
        if (img.cap.isNotEmpty) ...[
          const SizedBox(height: 10),
          Text(img.cap, style: TextStyle(fontSize: 12.5, height: 1.4, color: AppColors.textSecondary)),
        ],
        const SizedBox(height: 4),
        Row(children: [
          Expanded(
            child: Text('Натисніть на карту, щоб збільшити',
                style: TextStyle(fontSize: 11.5, color: AppColors.textMuted)),
          ),
          if (!_waiting)
            TextButton.icon(
              onPressed: _request,
              icon: const Icon(Icons.refresh_rounded, size: 18),
              label: const Text('Оновити'),
            ),
        ]),
        if (_waiting) _progress(),
      ]);
    } else if (_loading) {
      body = const Padding(
        padding: EdgeInsets.all(24),
        child: Center(child: CircularProgressIndicator(strokeWidth: 2)),
      );
    } else if (_waiting) {
      body = _progress();
    } else {
      body = Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text(
          'Та сама карта, що бот публікує вранці: треки дронів і ракет, райони пусків, '
          'вибухи, звіт ПС ЗСУ — за вибраний період.',
          style: TextStyle(fontSize: 13, height: 1.4, color: AppColors.textSecondary),
        ),
        if (_msg != null) ...[
          const SizedBox(height: 8),
          Text(_msg!, style: TextStyle(fontSize: 12.5, color: AppColors.threat)),
        ],
        const SizedBox(height: 12),
        Align(
          alignment: Alignment.centerLeft,
          child: FilledButton.icon(
            onPressed: _request,
            icon: const Icon(Icons.refresh_rounded, size: 18),
            label: const Text('Спробувати ще'),
          ),
        ),
      ]);
    }
    return ChartCard(
      title: 'Карта як у бота',
      subtitle: '${widget.label} · треки, пуски, вибухи',
      icon: Icons.map_outlined,
      accent: AppColors.night,
      child: body,
    );
  }

  Widget _progress() => Padding(
        padding: const EdgeInsets.symmetric(vertical: 10),
        child: Row(children: [
          const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)),
          const SizedBox(width: 12),
          Expanded(
            child: Text(_msg ?? 'Чекаю на сервер…',
                style: TextStyle(fontSize: 13, color: AppColors.textSecondary)),
          ),
        ]),
      );

  Widget _hint(String t) => Text(t, style: TextStyle(fontSize: 13, height: 1.4, color: AppColors.textSecondary));
}
