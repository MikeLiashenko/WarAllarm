import 'package:flutter/material.dart';

/// The primary destinations. «Зараз» (the situation dashboard) is home; the
/// full-screen map is its own tab.
enum AppTab { now, map, analytics, summary, myPlaces, chat, ai, settings, apiKeys }

extension AppTabInfo on AppTab {
  String get label => switch (this) {
        AppTab.now => 'Зараз',
        AppTab.map => 'Карта',
        AppTab.analytics => 'Аналітика',
        AppTab.summary => 'Підсумки',
        AppTab.myPlaces => 'Мої місця',
        AppTab.settings => 'Налаштування',
        AppTab.chat => 'Чат',
        AppTab.ai => 'AI-помічник',
        AppTab.apiKeys => 'API · Дані',
      };

  IconData get icon => switch (this) {
        AppTab.now => Icons.radar_rounded,
        AppTab.map => Icons.map_outlined,
        AppTab.analytics => Icons.insights_outlined,
        AppTab.summary => Icons.summarize_outlined,
        AppTab.myPlaces => Icons.place_outlined,
        AppTab.settings => Icons.tune_rounded,
        AppTab.chat => Icons.forum_outlined,
        AppTab.ai => Icons.auto_awesome_outlined,
        AppTab.apiKeys => Icons.data_object_rounded,
      };

  IconData get activeIcon => switch (this) {
        AppTab.now => Icons.radar_rounded,
        AppTab.map => Icons.map_rounded,
        AppTab.analytics => Icons.insights_rounded,
        AppTab.summary => Icons.summarize_rounded,
        AppTab.myPlaces => Icons.place_rounded,
        AppTab.settings => Icons.tune_rounded,
        AppTab.chat => Icons.forum_rounded,
        AppTab.ai => Icons.auto_awesome_rounded,
        AppTab.apiKeys => Icons.data_object_rounded,
      };
}

/// Tracks the active tab.
class NavController extends ChangeNotifier {
  AppTab _tab = AppTab.now;
  AppTab get tab => _tab;

  void select(AppTab tab) {
    if (_tab == tab) return;
    _tab = tab;
    notifyListeners();
  }
}
