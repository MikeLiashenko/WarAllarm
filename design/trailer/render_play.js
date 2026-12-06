const puppeteer = require('C:/Work/video-engine/node_modules/puppeteer');
(async () => {
  const [dir, mode] = process.argv.slice(2);
  const b = await puppeteer.launch({ headless: true, args: ['--allow-file-access-from-files'] });
  const p = await b.newPage(); await p.setViewport({ width: 960, height: 540, deviceScaleFactor: 2 });
  const errs = []; p.on('pageerror', e => errs.push(e.message));
  await p.goto('file:///' + dir.replace(/\\/g, '/') + '/trailer_play.html'); await p.evaluate(() => window.ready());
  const FPS = 30, N = 65 * FPS;
  const times = mode === 'preview' ? [3.5, 7.5, 12.2, 17.0, 20.0, 22.5, 25.5, 28.0, 31.0, 36.0, 42.0, 45.5, 47.2, 52.0, 58.0, 63.5] : null;
  const fs = require('fs'); fs.mkdirSync(dir + '/outp', { recursive: true });
  if (times) { for (const t of times) { await p.evaluate(t => render(t), t); await p.screenshot({ path: `${dir}/outp/p_${t}.png` }); } }
  else for (let i = 0; i < N; i++) { await p.evaluate(t => render(t), i / FPS); await p.screenshot({ path: `${dir}/outp/f${String(i).padStart(5, '0')}.png` }); }
  console.log('errs', errs); await b.close();
})();
