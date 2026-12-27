#!/usr/bin/env bash
# ── WarAlarm · оновити сервер БЕЗ ПК (запускати на самому сервері) ──────────────
#   curl -fsSL https://github.com/MikeLiashenko/WarAllarm/releases/download/server-latest/server-update.sh | bash
# Бере готову програму з релізу server-latest (її збирає GitHub Actions), кладе в /opt/waralarm
# і перезапускає контейнер. Папку /opt/waralarm/data (секрети, сесія Telegram) НЕ чіпає.
set -euo pipefail
URL="https://github.com/MikeLiashenko/WarAllarm/releases/download/server-latest/waralarm-server.tgz"
DIR=/opt/waralarm

command -v docker >/dev/null || { echo "🐳 Ставлю Docker …"; curl -fsSL https://get.docker.com | sudo sh; }
sudo mkdir -p "$DIR/data"
cd "$DIR"
[ -f data/WTelegram.session ] || echo "⚠ Немає $DIR/data/WTelegram.session — скрипт покаже QR для входу в Telegram."
[ -f data/secrets.local.txt ] || echo "⚠ Немає $DIR/data/secrets.local.txt — без нього Reader не стартує."

echo "⬇ Завантажую свіжу збірку …"
curl -fL --retry 4 "$URL" -o /tmp/waralarm-server.tgz
sudo rm -rf app
sudo tar xzf /tmp/waralarm-server.tgz
rm -f /tmp/waralarm-server.tgz
echo "📦 Збірка: $(cat app/BUILD_COMMIT 2>/dev/null || echo '?')"

echo "🚀 Перезапуск …"
# Ручні «docker compose run» тримають сесію Telegram — прибрати, інакше новий контейнер не стартує.
sudo docker ps -aq --filter label=com.docker.compose.oneoff=True | xargs -r sudo docker rm -f
START="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
sudo docker compose up -d --build --force-recreate
sudo docker image prune -f >/dev/null 2>&1 || true

# Чекаємо вхід. Сесія жива — секунди. Сесії немає — показуємо QR (код не потрібен, його Telegram може й не прислати).
# Стан пише програма (TgLogin.cs): data/telegram_login_state.txt = wait / qr / code / flood N / error … / ok.
echo "⏳ Чекаю на вхід у Telegram …"
st() { sudo cat "data/$1" 2>/dev/null || true; }
put() { printf '%s' "$2" | sudo tee "data/$1" >/dev/null; }
how=qr; shown=""; asked_code=0; asked_pw=0; t0=$SECONDS; seen=""
while [ $((SECONDS-t0)) -lt 900 ]; do
  L="$(sudo docker compose logs --no-log-prefix --since "$START" 2>/dev/null || true)"
  if grep -q "Вошли как" <<<"$L"; then break; fi
  S="$(st telegram_login_state.txt)"
  # Пароль 2FA (хмарний) — питають після QR так само, як після коду.
  if [ "$(grep -c "чекаю.*telegram_password.txt" <<<"$L" || true)" -gt "$asked_pw" ]; then
    asked_pw=$((asked_pw+1)); echo
    read -rsp "🔐 Хмарний пароль Telegram (двоетапна перевірка): " pw </dev/tty; echo
    put telegram_password.txt "$pw"; echo "⏳ Перевіряю …"; sleep 3; continue
  fi
  if [ "$(grep -c "чекаю.*telegram_code.txt" <<<"$L" || true)" -gt "$asked_code" ]; then
    asked_code=$((asked_code+1))
    echo "📲 Код — у застосунку Telegram, чат «Telegram» (не SMS)."
    read -rp "🔢 Введи код: " code </dev/tty
    put telegram_code.txt "$code"; sleep 3; continue
  fi
  case "$S" in
    wait) if [ -z "$(st telegram_login.txt)" ]; then put telegram_login.txt "$how"; fi ;;
    flood*|error*) if [ "$S" != "$seen" ]; then
        seen="$S"
        case "$S" in
          flood*) echo "⏳ Telegram просить зачекати ${S#flood } хв (спосіб: $how)." ;;
          *) echo "⚠ Вхід не вдався: ${S#error }" ;;
        esac
        [ "$how" = code ] && { echo "↩ Повертаюсь до QR."; how=qr; }
      fi ;;
    qr) Q="$(st telegram_qr.txt)"
      if [ -n "$Q" ] && [ "$Q" != "$shown" ]; then
        shown="$Q"; clear 2>/dev/null || true
        printf '%s\n\n' "$Q"
        echo "📱 На телефоні: Telegram → Налаштування → Пристрої → Підключити пристрій → наведи камеру на цей QR."
        echo "   Телефон має бути з ТИМ акаунтом, яким радар читає канали. QR сам міняється кожні ~30 с."
        echo "   Не вміщається? Збільш вікно або зменш шрифт. Увійти кодом замість QR: натисни  k"
      fi ;;
  esac
  key=""; read -rsn1 -t 2 key 2>/dev/null </dev/tty || sleep 1
  if [ "$key" = k ] && [ "$how" = qr ]; then
    how=code; echo "🔁 Перемикаю на вхід кодом …"
    put telegram_login.txt code
    START="$(date -u +%Y-%m-%dT%H:%M:%SZ)"; asked_code=0; asked_pw=0
    sudo docker compose restart -t 5 >/dev/null 2>&1 || true
  fi
done
sudo docker compose logs --tail 15
# Не «logs | grep -q»: grep виходить на першому збігу, logs падає від SIGPIPE, і pipefail писав «Входу ще немає» після успішного входу.
L="$(sudo docker compose logs --no-log-prefix --since "$START" 2>/dev/null || true)"
if grep -q "Вошли как" <<<"$L"; then
  echo "✅ Готово, Reader працює. Логи:  cd $DIR && sudo docker compose logs -f"
else
  echo "⚠ Входу ще немає. Програма чекає — просто запусти цю команду ще раз. Логи:  cd $DIR && sudo docker compose logs --tail 30"
fi
