import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../firebase_config.dart';
import '../theme/app_colors.dart';
import '../theme/app_theme.dart';
import '../widgets/glass_container.dart';
import '../widgets/section_header.dart';
import '../widgets/ui_kit.dart';
import 'home_shell.dart';

/// API · Дані — the app's data as plain JSON over public HTTP (no key needed).
/// The Reader publishes live state to Firebase RTDB; these endpoints return it.
class ApiKeysScreen extends StatefulWidget {
  const ApiKeysScreen({super.key});

  @override
  State<ApiKeysScreen> createState() => _ApiKeysScreenState();
}

class _ApiKeysScreenState extends State<ApiKeysScreen> {
  int _lang = 0; // 0=Python 1=JS 2=cURL
  static const _langs = ['Python', 'JavaScript', 'cURL'];

  String get _base => FirebaseConfig.databaseUrl;
  static const _alerts = 'https://vadimklimenko.com/map/statuses.json';

  @override
  Widget build(BuildContext context) {
    return PageBody(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'API · Дані',
            subtitle: 'Живі дані у JSON — цілі, тривоги, стан. Без ключа.',
            icon: Icons.data_object_rounded,
            iconColor: AppColors.warn,
          ),
          const SizedBox(height: 16),

          Notice(
            color: AppColors.primary,
            icon: Icons.public_rounded,
            title: 'Публічно, без ключа',
            body: 'Звичайні GET-запити, відповідь — JSON. Дані наживо оновлює сервер WarAlarm, '
                'офіційні тривоги — окреме джерело.',
          ),
          const SizedBox(height: 14),
          _BaseUrl(url: _base, onCopy: _copy),
          const SizedBox(height: 22),

          SectionLabel('Ендпоінти', count: '6'),
          _Endpoint(
            title: 'Стан і цілі',
            desc: 'Все одразу: цілі (threats[]), дім, налаштування, аналітика.',
            url: '$_base/state.json',
            onCopy: _copy,
          ),
          _Endpoint(
            title: 'Тільки цілі',
            desc: 'Масив цілей: label, cat, lat, lon, place, dir, stage, '
                'dist(км), eta(хв), n(×скільки). null = чисто.',
            url: '$_base/state/threats.json',
            onCopy: _copy,
          ),
          _Endpoint(
            title: 'Ймовірність удару',
            desc: 'risk: шанс удару (0–99%) по дому й місцях — percent, verdict '
                '(прилетить/навряд), cls, byKind{тип:%}, factors[]. Рахує сервер.',
            url: '$_base/state/risk.json',
            onCopy: _copy,
          ),
          _Endpoint(
            title: 'Тривоги по областях',
            desc: 'alerts: red[]/yellow[] (назви областей), redCount/yellowCount, '
                'byOblast{область:red|yellow}, ts. Оновлюється щохвилини.',
            url: '$_base/state/alerts.json',
            onCopy: _copy,
          ),
          _Endpoint(
            title: 'Аналітика (журнал тривог)',
            desc: 'rows[]: d(дата), h(година), k(тип), z(зона), g(рівень).',
            url: '$_base/state/rows.json',
            onCopy: _copy,
          ),
          _Endpoint(
            title: 'Офіційна карта тривог',
            desc: 'states{}: по кожній області — enabled, alert_level '
                '(red/yellow), districts{}. Джерело офіційної карти.',
            url: _alerts,
            onCopy: _copy,
          ),
          const SizedBox(height: 12),

          // Code snippet
          GlassContainer(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Text('Приклад коду',
                        style: TextStyle(
                            fontSize: 15,
                            fontWeight: FontWeight.w700,
                            color: AppColors.textPrimary)),
                    const Spacer(),
                    _langTabs(),
                  ],
                ),
                const SizedBox(height: 14),
                _CodeBlock(
                  code: _snippet(_lang),
                  onCopy: () => _copy(_snippet(_lang), 'Код скопійовано'),
                ),
              ],
            ),
          ),
          const SizedBox(height: 90),
        ],
      ),
    );
  }

  Widget _langTabs() {
    return Container(
      padding: const EdgeInsets.all(4),
      decoration: BoxDecoration(
        color: AppColors.primarySoft.withValues(alpha: 0.6),
        borderRadius: BorderRadius.circular(12),
      ),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          for (var i = 0; i < _langs.length; i++)
            GestureDetector(
              onTap: () => setState(() => _lang = i),
              child: AnimatedContainer(
                duration: const Duration(milliseconds: 180),
                padding:
                    const EdgeInsets.symmetric(horizontal: 14, vertical: 7),
                decoration: BoxDecoration(
                  color: _lang == i ? AppColors.primary : Colors.transparent,
                  borderRadius: BorderRadius.circular(9),
                ),
                child: Text(
                  _langs[i],
                  style: TextStyle(
                    fontSize: 12.5,
                    fontWeight: FontWeight.w700,
                    color: _lang == i ? Colors.white : AppColors.textSecondary,
                  ),
                ),
              ),
            ),
        ],
      ),
    );
  }

  void _copy(String text, [String msg = 'Скопійовано']) {
    Clipboard.setData(ClipboardData(text: text));
    ScaffoldMessenger.of(context)
        .showSnackBar(SnackBar(content: Text(msg)));
  }

  String _snippet(int lang) {
    switch (lang) {
      case 0:
        return '''import requests

BASE = "$_base"

# Живі цілі + стан (публічно, без ключа)
data = requests.get(f"{BASE}/state.json").json() or {}
for t in (data.get("threats") or []):
    print(t["label"], t.get("place",""), t.get("dist"), "км",
          t.get("stageLabel",""))

# Ймовірність удару по дому
risk = requests.get(f"{BASE}/state/risk.json").json() or {}
home = risk.get("home") or {}
print("Дім:", home.get("percent"), "% —", home.get("verdict"))''';
      case 1:
        return '''const BASE = "$_base";

// Живі цілі + стан (публічно, без ключа)
const data = await (await fetch(`\${BASE}/state.json`)).json() ?? {};
for (const t of data.threats ?? []) {
  console.log(t.label, t.place ?? "", t.dist, "км", t.stageLabel ?? "");
}

// Ймовірність удару по дому
const risk = await (await fetch(`\${BASE}/state/risk.json`)).json() ?? {};
console.log("Дім:", risk.home?.percent, "% —", risk.home?.verdict);''';
      default:
        return 'curl "$_base/state/risk.json"';
    }
  }
}

/// Базова адреса — один раз, з кнопкою «копіювати»; у картках ендпоінтів — лише шлях.
class _BaseUrl extends StatelessWidget {
  const _BaseUrl({required this.url, required this.onCopy});
  final String url;
  final void Function(String, [String]) onCopy;

  @override
  Widget build(BuildContext context) {
    final host = Uri.tryParse(url)?.host ?? url;
    return GlassContainer(
      padding: const EdgeInsets.fromLTRB(14, 12, 6, 12),
      child: Row(
        children: [
          IconTile(Icons.dns_rounded, color: AppColors.primary, size: 38),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('БАЗОВА АДРЕСА', style: AppText.eyebrow().copyWith(fontSize: 10)),
                const SizedBox(height: 3),
                Text(host,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: TextStyle(fontFamily: 'monospace', fontSize: 12.5, color: AppColors.textPrimary)),
              ],
            ),
          ),
          IconButton(
            tooltip: 'Копіювати',
            onPressed: () => onCopy(url, 'Адресу скопійовано'),
            icon: Icon(Icons.copy_rounded, size: 18, color: AppColors.textSecondary),
          ),
        ],
      ),
    );
  }
}

class _Endpoint extends StatelessWidget {
  const _Endpoint({
    required this.title,
    required this.desc,
    required this.url,
    required this.onCopy,
  });
  final String title, desc, url;
  final void Function(String, [String]) onCopy;

  @override
  Widget build(BuildContext context) {
    final u = Uri.tryParse(url);
    final external = u != null && !url.startsWith(FirebaseConfig.databaseUrl);
    final path = u == null ? url : (external ? '${u.host}${u.path}' : u.path);
    return Container(
      margin: const EdgeInsets.only(bottom: 10),
      padding: const EdgeInsets.fromLTRB(14, 12, 6, 14),
      decoration: BoxDecoration(
        color: AppColors.surface,
        borderRadius: BorderRadius.circular(18),
        border: Border.all(color: AppColors.border),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Tag('GET', color: AppColors.safe),
              const SizedBox(width: 8),
              Expanded(
                child: Text(title,
                    style: TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, color: AppColors.textPrimary)),
              ),
              IconButton(
                tooltip: 'Копіювати адресу',
                onPressed: () => onCopy(url, 'Адресу скопійовано'),
                icon: Icon(Icons.copy_rounded, size: 18, color: AppColors.textSecondary),
              ),
            ],
          ),
          Padding(
            padding: const EdgeInsets.only(right: 8),
            child: Container(
              padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
              decoration: BoxDecoration(
                color: AppColors.textPrimary.withValues(alpha: AppColors.isDark ? 0.05 : 0.04),
                borderRadius: BorderRadius.circular(8),
              ),
              child: Text(path,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(fontFamily: 'monospace', fontSize: 12.5, color: AppColors.primary)),
            ),
          ),
          const SizedBox(height: 8),
          Padding(
            padding: const EdgeInsets.only(right: 8),
            child: Text(desc, style: TextStyle(fontSize: 12.5, color: AppColors.textSecondary, height: 1.4)),
          ),
        ],
      ),
    );
  }
}

class _CodeBlock extends StatelessWidget {
  const _CodeBlock({required this.code, required this.onCopy});
  final String code;
  final VoidCallback onCopy;

  @override
  Widget build(BuildContext context) {
    return Container(
      width: double.infinity,
      decoration: BoxDecoration(
        color: AppColors.isDark ? const Color(0xFF07090D) : const Color(0xFF111821),
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: AppColors.border),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 12, 8, 4),
            child: Row(
              children: [
                _dot(const Color(0xFFFF5F57)),
                _dot(const Color(0xFFFEBC2E)),
                _dot(const Color(0xFF28C840)),
                const Spacer(),
                TextButton.icon(
                  onPressed: onCopy,
                  icon: const Icon(Icons.copy_rounded,
                      size: 15, color: Colors.white70),
                  label: const Text('Копіювати',
                      style: TextStyle(color: Colors.white70, fontSize: 12.5)),
                ),
              ],
            ),
          ),
          Padding(
            padding: const EdgeInsets.fromLTRB(18, 4, 18, 18),
            child: SingleChildScrollView(
              scrollDirection: Axis.horizontal,
              child: SelectableText(
                code,
                style: const TextStyle(
                  fontFamily: 'monospace',
                  fontSize: 13,
                  height: 1.5,
                  color: Color(0xFFCFE7FF),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }

  Widget _dot(Color color) => Container(
        width: 11,
        height: 11,
        margin: const EdgeInsets.only(right: 7),
        decoration: BoxDecoration(color: color, shape: BoxShape.circle),
      );
}
