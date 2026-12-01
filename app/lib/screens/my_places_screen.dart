import 'package:flutter/material.dart';
import 'package:provider/provider.dart';

import '../controllers/alerts_controller.dart';
import '../controllers/map_data_controller.dart';
import '../controllers/places_controller.dart';
import '../controllers/settings_controller.dart';
import '../domain/motion.dart';
import '../domain/probability.dart';
import '../models/monitored_place.dart';
import '../data/places_gazetteer.dart';
import '../data/ukraine_geo.dart';
import '../models/saved_place.dart';
import '../theme/app_colors.dart';
import '../theme/app_theme.dart';
import '../widgets/glass_container.dart';
import '../widgets/ui_kit.dart';
import '../widgets/section_header.dart';
import 'home_shell.dart';

/// Everything searchable when adding a place: all ~5300 cities/towns/villages
/// (kCities, sorted big→small) plus our curated Kharkiv/Kyiv neighborhoods
/// (kGazetteer), de-duplicated by name.
final List<GeoPlace> _searchPlaces = () {
  final out = <GeoPlace>[];
  final seen = <String>{};
  for (final c in kCities) {
    if (seen.add(c.name.toLowerCase())) out.add(GeoPlace(c.name, c.lat, c.lon));
  }
  for (final g in kGazetteer) {
    if (seen.add(g.name.toLowerCase())) out.add(g);
  }
  return out;
}();

class MyPlacesScreen extends StatelessWidget {
  const MyPlacesScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final controller = context.watch<PlacesController>();
    final places = controller.places;

    return PageBody(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Мої місця',
            subtitle: 'Міста й райони, за якими стежить тривога',
            icon: Icons.place_rounded,
            iconColor: AppColors.safe,
          ),
          const SizedBox(height: 18),
          if (places.isEmpty)
            _EmptyPlaces(onAdd: () => _showAddDialog(context, controller))
          else ...[
            _PlacesSummary(places: places),
            const SizedBox(height: 22),
            SectionLabel('Місця', count: '${places.length}'),
            LayoutBuilder(
              builder: (context, c) {
                final columns = c.maxWidth > 760 ? 2 : 1;
                return GridView.builder(
                  shrinkWrap: true,
                  padding: EdgeInsets.zero,
                  physics: const NeverScrollableScrollPhysics(),
                  itemCount: places.length,
                  gridDelegate: SliverGridDelegateWithFixedCrossAxisCount(
                    crossAxisCount: columns,
                    mainAxisSpacing: 12,
                    crossAxisSpacing: 12,
                    mainAxisExtent: 124,
                  ),
                  itemBuilder: (context, i) =>
                      _PlaceCard(place: places[i], controller: controller),
                );
              },
            ),
            const SizedBox(height: 12),
            _AddTile(onTap: () => _showAddDialog(context, controller)),
            const SizedBox(height: 22),
            const _HowItWorks(),
          ],
          const SizedBox(height: 90),
        ],
      ),
    );
  }

  void _showAddDialog(BuildContext context, PlacesController controller) {
    showDialog<void>(
      context: context,
      builder: (context) => _AddPlaceDialog(controller: controller),
    );
  }
}

/// Стан усіх місць одним поглядом: скільки під наглядом, де тривога, де цілі поруч.
class _PlacesSummary extends StatelessWidget {
  const _PlacesSummary({required this.places});
  final List<SavedPlace> places;

  @override
  Widget build(BuildContext context) {
    final data = context.watch<MapDataController>();
    final alerts = context.watch<AlertsController>();
    final settings = context.watch<SettingsController>();
    int alarm = 0, near = 0, watched = 0;
    for (final p in places) {
      if (p.notify) watched++;
      final mp = MonitoredPlace(id: p.id, icon: '', name: p.name, lat: p.lat, lon: p.lng);
      if (officialLevelFor(mp, alerts.oblastWhole, alerts.raions) != null) alarm++;
      if (!data.isDemo &&
          data.targets.any((t) => kmBetween(p.lat, p.lng, t.lat, t.lon) <= settings.alarmRadiusKm * 2)) {
        near++;
      }
    }
    final (tone, title, sub) = alarm > 0
        ? (AppColors.threat, 'Тривога в ${_n(alarm, 'місці', 'місцях', 'місцях')}', 'Перевір укриття — деталі в картках нижче')
        : near > 0
            ? (AppColors.warn, 'Цілі поруч з ${_n(near, 'місцем', 'місцями', 'місцями')}', 'Тривоги ще немає — стеж за картою')
            : (AppColors.safe, 'Усюди спокійно', 'Ні тривог, ні цілей поруч з твоїми місцями');

    return Container(
      clipBehavior: Clip.antiAlias,
      decoration: BoxDecoration(
        color: AppColors.surface,
        borderRadius: BorderRadius.circular(AppRadii.xl + 4),
        border: Border.all(color: tone.withValues(alpha: alarm > 0 ? 0.55 : 0.25)),
        gradient: RadialGradient(
          center: const Alignment(-0.9, -1.0),
          radius: 1.4,
          colors: [
            Color.alphaBlend(tone.withValues(alpha: AppColors.isDark ? 0.18 : 0.12), AppColors.surface),
            AppColors.surface,
          ],
        ),
        boxShadow: [
          BoxShadow(color: tone.withValues(alpha: 0.12), blurRadius: 40, spreadRadius: -12, offset: const Offset(0, 18)),
        ],
      ),
      padding: const EdgeInsets.fromLTRB(18, 18, 18, 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              LiveDot(color: tone, size: 9, pulse: alarm > 0 || near > 0),
              const SizedBox(width: 4),
              Expanded(
                child: Text(title,
                    style: TextStyle(
                        fontSize: 20, fontWeight: FontWeight.w800, letterSpacing: -0.4, color: AppColors.textPrimary)),
              ),
            ],
          ),
          const SizedBox(height: 4),
          Padding(
            padding: const EdgeInsets.only(left: 2),
            child: Text(sub, style: TextStyle(fontSize: 13, color: AppColors.textSecondary)),
          ),
          const SizedBox(height: 16),
          Container(
            padding: const EdgeInsets.fromLTRB(14, 12, 14, 12),
            decoration: BoxDecoration(
              color: AppColors.textPrimary.withValues(alpha: AppColors.isDark ? 0.04 : 0.03),
              borderRadius: BorderRadius.circular(AppRadii.lg),
              border: Border.all(color: AppColors.border),
            ),
            child: Row(
              children: [
                Expanded(child: Metric(value: '$watched', unit: '/ ${places.length}', label: 'Стежу')),
                Expanded(child: Metric(value: '$alarm', label: 'Тривога', color: alarm > 0 ? AppColors.threat : null)),
                Expanded(child: Metric(value: '$near', label: 'Цілі поруч', color: near > 0 ? AppColors.warn : null)),
              ],
            ),
          ),
        ],
      ),
    );
  }

  static String _n(int n, String one, String few, String many) {
    final m10 = n % 10, m100 = n % 100;
    final w = m10 == 1 && m100 != 11 ? one : (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) ? few : many;
    return '$n $w';
  }
}

/// «+ Додати місце» — пунктирна плитка під списком.
class _AddTile extends StatelessWidget {
  const _AddTile({required this.onTap});
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    return Material(
      color: Colors.transparent,
      child: InkWell(
        onTap: onTap,
        borderRadius: BorderRadius.circular(AppRadii.xl - 2),
        child: Container(
          padding: const EdgeInsets.symmetric(vertical: 16),
          decoration: BoxDecoration(
            borderRadius: BorderRadius.circular(AppRadii.xl - 2),
            border: Border.all(color: AppColors.primary.withValues(alpha: 0.35), width: 1.2),
            color: AppColors.primary.withValues(alpha: AppColors.isDark ? 0.06 : 0.04),
          ),
          child: Row(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              Icon(Icons.add_location_alt_rounded, size: 20, color: AppColors.primary),
              const SizedBox(width: 8),
              Text('Додати місто чи район',
                  style: TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, color: AppColors.primary)),
            ],
          ),
        ),
      ),
    );
  }
}

/// Коротко, як працює тривога для місць: радіус, офіційні тривоги, дзвіночок.
class _HowItWorks extends StatelessWidget {
  const _HowItWorks();

  @override
  Widget build(BuildContext context) {
    final r = context.watch<SettingsController>().alarmRadiusKm.round();
    Widget row(IconData icon, Color c, String title, String body) => Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              IconTile(icon, color: c, size: 34),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(title,
                        style: TextStyle(fontSize: 13.5, fontWeight: FontWeight.w700, color: AppColors.textPrimary)),
                    const SizedBox(height: 2),
                    Text(body, style: TextStyle(fontSize: 12.5, height: 1.4, color: AppColors.textSecondary)),
                  ],
                ),
              ),
            ],
          ),
        );
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        const SectionLabel('Як це працює'),
        GlassContainer(
          padding: const EdgeInsets.fromLTRB(14, 14, 14, 2),
          child: Column(
            children: [
              row(Icons.radar_rounded, AppColors.warn, 'Ціль ближче $r км',
                  'Сирена, коли шахед чи ракета підлітає ближче за радіус тривоги. Радіус — у Налаштуваннях.'),
              row(Icons.campaign_rounded, AppColors.threat, 'Офіційна тривога',
                  'Червоне — тривога в районі місця, жовте — лише в частині області.'),
              row(Icons.notifications_active_rounded, AppColors.primary, 'Дзвіночок',
                  'Вимкни, щоб місце лише показувалось, але не будило сиреною.'),
            ],
          ),
        ),
      ],
    );
  }
}

class _EmptyPlaces extends StatelessWidget {
  const _EmptyPlaces({required this.onAdd});
  final VoidCallback onAdd;

  @override
  Widget build(BuildContext context) {
    return GlassContainer(
      padding: const EdgeInsets.symmetric(vertical: 40, horizontal: 20),
      child: Column(
        children: [
          IconTile(Icons.add_location_alt_rounded, color: AppColors.primary, size: 64),
          const SizedBox(height: 16),
          Text('Ще немає збережених місць',
              style: TextStyle(fontSize: 17, fontWeight: FontWeight.w800, color: AppColors.textPrimary)),
          const SizedBox(height: 6),
          Text('Додай місто чи район — і тривога стежитиме за ним: дім, навчання, родичі.',
              textAlign: TextAlign.center,
              style: TextStyle(fontSize: 13, height: 1.4, color: AppColors.textSecondary)),
          const SizedBox(height: 18),
          FilledButton.icon(
            onPressed: onAdd,
            icon: const Icon(Icons.add_rounded, size: 19),
            label: const Text('Додати перше місце'),
          ),
        ],
      ),
    );
  }
}

/// Add a place by typing a city name — coordinates are resolved automatically
/// from the built-in Ukrainian city list. No manual latitude/longitude.
class _AddPlaceDialog extends StatefulWidget {
  const _AddPlaceDialog({required this.controller});
  final PlacesController controller;

  @override
  State<_AddPlaceDialog> createState() => _AddPlaceDialogState();
}

class _AddPlaceDialogState extends State<_AddPlaceDialog> {
  final _ctl = TextEditingController();
  String _q = '';

  @override
  void dispose() {
    _ctl.dispose();
    super.dispose();
  }

  // Нормалізація для пошуку: прибираємо пробіли/дефіси/апострофи/«й», щоб
  // «603 мікрорайон», «603-мікрорайон», «603-й мкр» знаходили «603-й мікрорайон».
  static String _norm(String s) => s
      .toLowerCase()
      .replaceAll('мікрорайон', 'мкр')
      .replaceAll('-й', '')
      .replaceAll(RegExp(r"[\s\-'ʼ’]"), '');

  List<GeoPlace> get _matches {
    final q = _q.trim().toLowerCase();
    if (q.isEmpty) {
      // Biggest cities as a starting set.
      return _searchPlaces.take(12).toList();
    }
    final nq = _norm(q);
    final starts = <GeoPlace>[];
    final contains = <GeoPlace>[];
    for (final c in _searchPlaces) {
      final n = c.name.toLowerCase();
      if (n.startsWith(q)) {
        starts.add(c);
      } else if (n.contains(q) || (nq.length >= 2 && _norm(n).contains(nq))) {
        contains.add(c);
      }
      if (starts.length >= 30) break; // enough prefix matches
    }
    return [...starts, ...contains].take(20).toList();
  }

  void _pick(GeoPlace c) {
    widget.controller.add(name: c.name, region: '', lat: c.lat, lng: c.lon);
    Navigator.pop(context);
  }

  @override
  Widget build(BuildContext context) {
    final matches = _matches;
    return AlertDialog(
      backgroundColor: AppColors.surface,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(20)),
      title: const Text('Додати місто'),
      content: SizedBox(
        width: 360,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: _ctl,
              autofocus: true,
              onChanged: (v) => setState(() => _q = v),
              decoration: const InputDecoration(
                hintText: 'Почни писати місто…',
                prefixIcon: Icon(Icons.search_rounded, size: 20),
              ),
            ),
            const SizedBox(height: 12),
            ConstrainedBox(
              constraints: const BoxConstraints(maxHeight: 260),
              child: matches.isEmpty
                  ? Padding(
                      padding: EdgeInsets.symmetric(vertical: 20),
                      child: Text(
                        'Не знайшов такого міста 🤔\nСпробуй іншу назву українською.',
                        textAlign: TextAlign.center,
                        style: TextStyle(color: AppColors.textSecondary),
                      ),
                    )
                  : ListView.separated(
                      shrinkWrap: true,
                      itemCount: matches.length,
                      separatorBuilder: (_, _) =>
                          Divider(height: 1, color: AppColors.divider),
                      itemBuilder: (context, i) {
                        final c = matches[i];
                        return ListTile(
                          contentPadding:
                              const EdgeInsets.symmetric(horizontal: 6),
                          leading: Icon(Icons.location_on_rounded,
                              color: AppColors.primary),
                          title: Text(c.name,
                              style: TextStyle(
                                  fontWeight: FontWeight.w600,
                                  color: AppColors.textPrimary)),
                          onTap: () => _pick(c),
                        );
                      },
                    ),
            ),
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(context),
          child: const Text('Скасувати'),
        ),
      ],
    );
  }
}

class _PlaceCard extends StatelessWidget {
  const _PlaceCard({required this.place, required this.controller});
  final SavedPlace place;
  final PlacesController controller;

  @override
  Widget build(BuildContext context) {
    final data = context.watch<MapDataController>();
    final alerts = context.watch<AlertsController>();
    final settings = context.watch<SettingsController>();
    final mp = MonitoredPlace(id: place.id, icon: '', name: place.name, lat: place.lat, lon: place.lng);
    final level = officialLevelFor(mp, alerts.oblastWhole, alerts.raions);
    final dists = data.isDemo
        ? <double>[]
        : (data.targets.map((t) => kmBetween(place.lat, place.lng, t.lat, t.lon)).toList()..sort());
    final near = dists.where((d) => d <= settings.alarmRadiusKm * 2).length;
    final nearest = dists.isEmpty ? null : dists.first;

    final (tone, status) = level == 'red'
        ? (AppColors.threat, 'Повітряна тривога')
        : level == 'yellow'
            ? (AppColors.warn, 'Тривога в частині області')
            : near > 0
                ? (AppColors.warn, 'Цілі поруч: $near')
                : (AppColors.safe, 'Спокійно');

    return Container(
      clipBehavior: Clip.antiAlias,
      decoration: BoxDecoration(
        color: AppColors.surface,
        gradient: LinearGradient(
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
          colors: [
            Color.alphaBlend(tone.withValues(alpha: AppColors.isDark ? 0.10 : 0.06), AppColors.surface),
            AppColors.surface,
          ],
        ),
        borderRadius: BorderRadius.circular(AppRadii.xl - 2),
        border: Border.all(color: tone.withValues(alpha: level == null && near == 0 ? 0.18 : 0.45)),
      ),
      padding: const EdgeInsets.fromLTRB(16, 14, 8, 14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              IconTile(Icons.location_city_rounded, color: place.notify ? tone : AppColors.textMuted, size: 44),
              const SizedBox(width: 14),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      place.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(
                        fontSize: 17,
                        fontWeight: FontWeight.w800,
                        letterSpacing: -0.3,
                        color: AppColors.textPrimary,
                      ),
                    ),
                    const SizedBox(height: 4),
                    Row(
                      children: [
                        LiveDot(color: tone, size: 7, pulse: level != null || near > 0),
                        Flexible(
                          child: Text(status,
                              overflow: TextOverflow.ellipsis,
                              style: TextStyle(fontSize: 13, fontWeight: FontWeight.w700, color: tone)),
                        ),
                      ],
                    ),
                  ],
                ),
              ),
              IconButton(
                tooltip: place.notify ? 'Сповіщення увімкнено' : 'Сповіщення вимкнено',
                onPressed: () => controller.toggleNotify(place.id),
                style: IconButton.styleFrom(
                  backgroundColor: place.notify
                      ? AppColors.primary.withValues(alpha: 0.14)
                      : AppColors.surface2,
                ),
                icon: Icon(
                  place.notify ? Icons.notifications_active_rounded : Icons.notifications_off_outlined,
                  color: place.notify ? AppColors.primary : AppColors.textMuted,
                  size: 21,
                ),
              ),
              IconButton(
                tooltip: 'Видалити',
                onPressed: () => controller.remove(place.id),
                icon: Icon(Icons.delete_outline_rounded, color: AppColors.textMuted, size: 21),
              ),
            ],
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              _chip(Icons.near_me_rounded,
                  nearest == null ? 'цілей немає' : 'найближча ${nearest.round()} км'),
              const SizedBox(width: 8),
              _chip(Icons.public_rounded, place.region.isEmpty ? 'Україна' : place.region),
              if (level != null) ...[
                const SizedBox(width: 8),
                Tag(level == 'red' ? 'ТРИВОГА' : 'ЧАСТКОВО', color: tone),
              ],
            ],
          ),
        ],
      ),
    );
  }

  Widget _chip(IconData icon, String text) => Flexible(
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 5),
          decoration: BoxDecoration(
            color: AppColors.textPrimary.withValues(alpha: AppColors.isDark ? 0.05 : 0.04),
            borderRadius: BorderRadius.circular(8),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(icon, size: 13, color: AppColors.textMuted),
              const SizedBox(width: 5),
              Flexible(
                child: Text(text,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: TextStyle(
                        fontSize: 12, color: AppColors.textSecondary, fontFeatures: AppText.tabular)),
              ),
            ],
          ),
        ),
      );
}
