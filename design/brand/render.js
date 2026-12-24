// SVG → PNG (Playwright/Chromium). Спершу build.py.
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path');
const ROOT = path.join(__dirname, '..', '..');
const OUT = [
  ['WarAlarm.svg', 'WarAlarm.png', 1024],                       // аватар бота / каналу в Telegram
  ['WarAlarm.svg', 'site/apple-touch-icon.png', 180],
  ['WarAlarm-rounded.svg', 'src/Reader/assets/logo.png', 128],  // логотип на картинках карти бота
];
(async () => {
  const b = await chromium.launch();
  for (const [src, out, n] of OUT) {
    const p = await b.newPage({ viewport: { width: n, height: n } });
    const uri = 'data:image/svg+xml;base64,' + fs.readFileSync(path.join(ROOT, src)).toString('base64');
    await p.setContent(`<body style="margin:0"><img style="display:block" width=${n} height=${n} src="${uri}">`);
    await p.locator('img').evaluate(i => i.decode());
    await p.screenshot({ path: path.join(ROOT, out), omitBackground: true });
  }
  await b.close();
})();
