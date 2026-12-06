// Рендер трейлера під «Midnight Perimeter»: node render_mp.js <тека> preview | full [from] [to]
// Тека: trailer_mp.html, icon.png, shots/<кадр>/0000…0149.png (з liveshots_mp.js). Кадри → <тека>/outm/f00000.jpg
const puppeteer = require('C:/Work/video-engine/node_modules/puppeteer');
const fs = require('fs');
(async () => {
  const [dir, mode, from, to] = process.argv.slice(2);
  const b = await puppeteer.launch({ headless: true, args: ['--allow-file-access-from-files'] });
  const p = await b.newPage(); await p.setViewport({ width: 960, height: 540, deviceScaleFactor: 2 });
  const errs = []; p.on('pageerror', e => errs.push(e.message)); p.on('console', m => { if (m.type() === 'error') errs.push(m.text()); });
  await p.goto('file:///' + dir.replace(/\\/g, '/') + '/trailer_mp.html'); await p.evaluate(() => window.ready());
  const FPS = 30, N = Math.round(180.2 * FPS), out = dir + '/outm'; fs.mkdirSync(out, { recursive: true });
  const shot = async (t, path) => { await p.evaluate(t => render(t), t); await p.screenshot({ path, type: 'jpeg', quality: 93 }); };
  if (mode === 'preview') {
    const B = k => 0.03 + k * 0.5;
    const ks = (process.argv[4] ? process.argv[4].split(',').map(Number) : [6, 15, 22, 29.5, 31.6, 32.3, 36, 41.2, 45, 52, 60, 66, 70, 79, 87, 93.5, 95, 97, 104, 114, 122, 131, 141.5, 143.5, 148, 155, 163, 170, 178, 186, 192.3, 197, 209, 214, 227, 234, 241, 248, 253.5, 255, 258.2, 270.6, 283, 290, 297, 300, 308, 316, 322, 328, 336, 346]);
    for (const k of ks) await shot(B(k), `${out}/p_${String(k).replace('.', '_')}.jpg`);
  } else {
    for (let i = +(from || 0); i < +(to || N); i++) await shot(i / FPS, `${out}/f${String(i).padStart(5, '0')}.jpg`);
  }
  console.log('errs', errs.slice(0, 10)); await b.close();
})();
