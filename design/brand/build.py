#!/usr/bin/env python3
"""Знак WarAlarm з тризубом — усюди, КРІМ застосунку.

Іконка застосунку (Android/iOS/Windows/web, app/) — ракета: Google Play 11.12 відхилив тризуб
(«зображення державної установи»). Тут — бот, сайт, канал.

    python3 design/brand/build.py      # пише SVG
    node design/brand/render.js        # SVG → PNG
"""
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, '..', '..')
sys.path.insert(0, os.path.join(HERE, '..', 'channels', 'src'))
from tpl import icon

tryzub = f'<path fill="url(#gold)" fill-rule="evenodd" d="{open(os.path.join(HERE, "tryzub.path")).read().strip()}"/>'
for path, rounded in (('WarAlarm.svg', False), ('WarAlarm-rounded.svg', True), ('site/icon.svg', True)):
    with open(os.path.join(ROOT, path), 'w', encoding='utf-8') as f:
        f.write(icon(tryzub, rounded=rounded) + '\n')
