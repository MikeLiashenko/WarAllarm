// Real live map (no demo): several shots, 150 frames each, with a slow live zoom / 3D turn.
const path = require('path'), http = require('http'), fs = require('fs');
const puppeteer = require('C:/Work/video-engine/node_modules/puppeteer');
const SITE = 'C:/Work/WarAlarm/site', OUT = process.argv[2];
const only = process.argv[3] ? process.argv[3].split(',') : null;
const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.json': 'application/json', '.png': 'image/png', '.svg': 'image/svg+xml' };
const srv = http.createServer((q, r) => {
  let p = decodeURIComponent(q.url.split('?')[0]); if (p.endsWith('/')) p += 'index.html';
  const f = path.join(SITE, p);
  fs.readFile(f, (e, d) => { if (e) { r.writeHead(404); r.end(); } else { r.writeHead(200, { 'Content-Type': types[path.extname(f)] || 'application/octet-stream' }); r.end(d); } });
}).listen(8765);
// name, clean (no panels), centre lon/lat (null = whole country), zoom from→to, 3D {yaw0, dyaw, pitch}
const SHOTS = [
  ['kyiv',    true,  [30.52, 50.45], 3.4, 4.2, null],
  ['east',    true,  [37.4, 48.2],  2.6, 3.2, null],
  ['south',   true,  [31.8, 46.8],  2.8, 3.3, null],
  ['d3w',     true,  [31.8, 48.9],  1.25, 1.45, { yaw0: -38, dyaw: 0.32, pitch: 52 }],
  ['d3k',     true,  [36.25, 49.99], 4.2, 4.8, { yaw0: 12, dyaw: -0.25, pitch: 58 }],
  ['ua',      false, null,         1,   1.08, null],
  ['uac',     true,  null,         1.1, 1.25, null],
  ['dnipro',  true,  [34.9, 47.95], 3.2, 3.8, null],
  ['north',   true,  [31.0, 50.95], 3.0, 3.5, null],
  ['kharkiv', true,  [36.6, 49.85], 3.6, 4.2, null],
  ['d3',      true,  [35.3, 48.3],  2.6, 2.9, { yaw0: -25, dyaw: 0.2, pitch: 50 }],
];
(async () => {
  const b = await puppeteer.launch({ headless: true });
  for (const [name, clean, c, z0, z1, d3] of SHOTS) {
    if (only && !only.includes(name)) continue;
    const dir = path.join(OUT, 'shots', name); fs.mkdirSync(dir, { recursive: true });
    const p = await b.newPage();
    await p.setViewport({ width: 960, height: 540, deviceScaleFactor: 2 });
    await p.goto('http://127.0.0.1:8765/', { waitUntil: 'networkidle2', timeout: 60000 });
    await new Promise(r => setTimeout(r, 9000));
    await p.evaluate(() => { const l = document.getElementById('legend'); if (l) l.classList.add('min'); });
    if (clean) await p.addStyleTag({ content: '#hud,#upd,#err,#zoom,#botBtn,#legend{display:none!important}' });
    if (d3) await p.evaluate(d => { cam.on = true; cam.pitch = d.pitch; cam.yaw = d.yaw0; baseKey = ''; }, d3);
    const setView = (s, ll) => p.evaluate((s, ll) => {
      view.s = 1; view.tx = 0; view.ty = 0;
      if (ll) { const [hx, hy] = PF(ll[0], ll[1]); camPrep();
        const cx = cam.on ? cam.cx : W / 2, cy = cam.on ? cam.cyc : H / 2;
        view.s = s; view.tx = cx - s * hx; view.ty = cy - s * hy; }
      else { const cx = W / 2, cy = H / 2; view.s = s; view.tx = cx - s * cx; view.ty = cy - s * cy; }
      clampView(); baseKey = '';
    }, s, ll);
    for (let i = 0; i < 150; i++) {
      const k = i / 149, e = k * k * (3 - 2 * k);
      await setView(z0 + (z1 - z0) * e, c);
      if (d3) await p.evaluate((y) => { cam.yaw = y; baseKey = ''; }, d3.yaw0 + d3.dyaw * i);
      await new Promise(r => setTimeout(r, 45));
      await p.screenshot({ path: path.join(dir, String(i).padStart(4, '0') + '.png') });
    }
    console.log(name, await p.$eval('#sub', e => e.textContent).catch(() => ''), '|', await p.$eval('#upd', e => e.textContent).catch(() => ''));
    await p.close();
  }
  await b.close(); srv.close();
})().catch(e => { console.error(e); process.exit(1); });
