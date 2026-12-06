// Обкладинка трейлера: node cover.js <тека> → <тека>/cover_1920.png і cover_1280.jpg
const puppeteer = require('C:/Work/video-engine/node_modules/puppeteer');
(async () => {
  const dir = process.argv[2].replace(/\\/g, '/');
  const b = await puppeteer.launch({ headless: true, args: ['--allow-file-access-from-files'] });
  const p = await b.newPage();
  for (const [w, scale, name, type] of [[1920, 2, 'cover_1920.png', 'png'], [1280, 4 / 3, 'cover_1280.jpg', 'jpeg']]) {
    await p.setViewport({ width: 960, height: 540, deviceScaleFactor: scale });
    await p.goto('file:///' + dir + '/cover.html');
    await p.evaluate(() => Promise.all([document.fonts.ready, ...[...document.images].map(i => i.decode().catch(() => {}))]));
    await p.screenshot(type === 'png' ? { path: `${dir}/${name}` } : { path: `${dir}/${name}`, type, quality: 90 });
  }
  await b.close();
})();
