# Трейлер WarAlarm (реліз 06.12.2026)

## «Midnight Perimeter» — 1920×1080, 3:00, у долю (120 BPM, перша доля 0.03 с)

Сторінка перегляду: `site/trailer.html` → https://mikeliashenko.github.io/WarAllarm/site/trailer.html (відео — `site/trailer/WarAlarm_trailer.mp4`).
Структура треку (долі): інтро 0–32 · дроп 32 · B 64–92 · пауза 92–96 · кульмінація 96–160 · брейкдаун 160–192 · дроп 192 · B2 224–252 · пауза 252–256 · кульмінація 256–320 · фінал 320+.
1. `node liveshots_mp.js <тека>` — 11 кадрів живої карти (уся країна, регіони, 3D) → `<тека>/shots/…`. Знімати, коли на карті є цілі.
2. У теку: `trailer_mp.html`, `icon.png` (= `app/assets/icon/waralarm_1024.png`). Екрани застосунку беруться з `design/play/screenshots/`.
3. `node render_mp.js <тека> preview` — ключові кадри; `full <from> <to>` — кадри `outm/f00000.jpg` (5406 шт., можна кількома процесами паралельно).
4. `ffmpeg -framerate 30 -i outm/f%05d.jpg -i Midnight_Perimeter.mp3 -c:v libx264 -preset slow -crf 21 -pix_fmt yuv420p -movflags +faststart -c:a aac -b:a 192k -shortest WarAlarm_trailer.mp4`

## Google Play — «WarAlarm · Розумна тривога», 1920×1080, 65 с

Справжня жива карта (не демо), різні кадри: уся Україна, Дніпропетровщина, північ, Харківщина, 3D.
Рендер — puppeteer із `C:/Work/video-engine/node_modules` і системний ffmpeg.
1. `node liveshots.js <тека>` — сайт `site/` (свій http-сервер на 8765), живі дані → `<тека>/shots/{ua,uac,dnipro,north,kharkiv,d3}/0000…0149.png`.
   Знімати під час атаки, коли на карті є цілі; центри й масштаби кадрів — масив `SHOTS`. Можна по одному: `node liveshots.js <тека> d3`.
   Дату й час знімка — у `trailer_play.html` (`#shotcap`, `#fmE`).
2. У ту саму теку `trailer_play.html`, `render_play.js`, `icon.png` (= `app/assets/icon/waralarm_1024.png`);
   `node render_play.js <тека> preview` — ключові кадри, `full` — 1950 кадрів у `outp/`.
3. Музика синтезована (без авторських прав): `music.py` з `D = 66.0` → `ffmpeg -i music66.wav -t 65 -af "afade=t=in:d=0.8,afade=t=out:st=61.5:d=3.5,loudnorm=I=-16:TP=-1.5" -ar 48000 -ac 2 music.wav`.
4. `ffmpeg -framerate 30 -i outp/f%05d.png -i music.wav -c:v libx264 -crf 19 -pix_fmt yuv420p -c:a aac -b:a 192k -shortest WarAlarm_trailer_play.mp4`
5. Джаз (свінг 120 BPM: Rhodes, контрабас, щітки, приглушена труба; синтезований, без авторських прав):
   `python jazz.py jazz_raw.wav 65` → `ffmpeg -i jazz_raw.wav -af "loudnorm=I=-16:TP=-1.5" -ar 48000 -ac 2 jazz.wav` →
   `ffmpeg -i WarAlarm_trailer_play.mp4 -i jazz.wav -map 0:v -map 1:a -c:v copy -c:a aac -b:a 192k -shortest WarAlarm_trailer_play_jazz.mp4`.

**Повний — 1920×1080, 2:54, під трек «sector_breach_1.mp3» (120 BPM, сцени зміщуються точно в долю):**
`trailer_full.html` + `render_full.js` (кадри в `outf/`; можна рендерити шматками: `node render_full.js <тека> full 0 1745` …).
Потрібні ті самі `live/`, `livec/`, `icon.png`. Зібрати: `ffmpeg -framerate 30 -i outf/f%05d.png -i sector_breach_1.mp3 -c:v libx264 -crf 20 -pix_fmt yuv420p -c:a aac -b:a 192k -shortest WarAlarm_trailer_full.mp4`.
Сцени — `<section data-a data-b>` у долях треку (доля = 0.49923 с, перша — 0.117 с); елементи з'являються за `data-at` (с від початку сцени).

**Основний — горизонтальний 1920×1080, 60 с** (`trailer_h.html`):
1. Справжня жива карта: `python3 -m http.server 8765` у `site/`, далі `node liveframes.js <тека>` (знімок сайту як є → `live/`)
   і `node liveframes_c.js <тека>` (та сама карта без панелей → `livec/`). Знімати під час атаки, коли на карті є цілі.
2. У ту саму теку: `trailer_h.html`, `render_h.js`, іконка `icon.png` (= `app/assets/icon/waralarm_1024.png`).
   `node render_h.js <тека> preview` — 12 ключових кадрів, `full` — 1800 кадрів у `outh/`.
3. Музика — Kevin MacLeod, incompetech.com, ліцензія CC BY 4.0 (у пості обовʼязково вказати автора):
   «Floating Cities» з 50-ї секунди (основна) або «Dreams Become Real» з 34-ї:
   `ffmpeg -ss 50 -t 60 -i Floating_Cities.mp3 -af "afade=t=in:d=0.8,afade=t=out:st=57:d=3,loudnorm=I=-16:TP=-1.5" -ar 48000 -ac 2 music.wav`.
   Запасний варіант без авторських прав — синтезована `python3 music.py music.wav`.
4. `ffmpeg -framerate 30 -i outh/f%05d.png -i music.wav -c:v libx264 -crf 19 -pix_fmt yuv420p -c:a aac -b:a 192k -shortest WarAlarm_trailer_1080p.mp4`

Дата, час, назви — сцена S6 у `trailer_h.html`; підпис під знімком карти — `#shotcap`.

## Вертикальний 1080×1920, 35 с

Вертикальне відео 1080×1920, 35 с, 30 кадрів/с — для Telegram, Reels, TikTok.

1. Кадри живої карти (сайт у демо-режимі):
   `python3 -m http.server 8765` у `site/`, далі `node mapframes.js <тека>` → `<тека>/map/0000…0149.png`.
2. Скопіювати `trailer.html` і `logo.svg` у ту саму теку, відрендерити кадри: `node render.js <тека> full`
   (`preview` — 10 ключових кадрів для перевірки).
3. Зібрати: `ffmpeg -framerate 30 -i out/f%05d.png -i audio.wav -c:v libx264 -crf 19 -pix_fmt yuv420p -c:a aac -shortest WarAlarm_trailer.mp4`.

Дата, час і назви — у `trailer.html` (сцена S6). Звук синтезований (гул, удари на зміні сцен), без сирени.
