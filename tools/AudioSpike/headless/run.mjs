// Block 1e, Task 1: the check page in Playwright's bundled Chromium and Firefox, headless (the e2e browsers).
//   node run.mjs <base url> [only]      e.g. node run.mjs http://audiospike:18640 V11,V12
// Writes /work/results/playwright-<browser>.json and prints one line per test.
import { writeFileSync, mkdirSync } from 'node:fs';
import { chromium, firefox } from 'playwright-core';

const base = process.argv[2] || 'http://audiospike:18640';
const only = process.argv[3] ? `&only=${process.argv[3]}` : '';
const browsers = [
  ['chromium', () => chromium.launch({ args: ['--autoplay-policy=no-user-gesture-required'] })],
  ['firefox', () => firefox.launch({ firefoxUserPrefs: { 'media.autoplay.default': 0, 'media.autoplay.blocking_policy': 0 } })],
];
mkdirSync('/work/results', { recursive: true });
const which = process.argv[4] ? process.argv[4].split(',') : browsers.map(([n]) => n);
for (const [name, launch] of browsers.filter(([n]) => which.includes(n))) {
  const browser = await launch();
  const page = await browser.newPage();
  page.on('pageerror', (e) => console.log(`${name} page error: ${e.message}`));
  page.on('console', (m) => { if (m.text().includes(': plays=')) console.log(`${name} progress ${m.text()}`); });
  await page.goto(`${base}/check.html?auto&label=playwright-${name}${only}`);
  await page.waitForFunction(() => window.__done === true, null, { timeout: 15 * 60 * 1000, polling: 1000 });
  const results = await page.evaluate(() => window.__results);
  results.browserVersion = browser.version();
  writeFileSync(`/work/results/playwright-${name}.json`, JSON.stringify(results, null, 2));
  console.log(`== ${name} ${browser.version()}; AudioContext ${JSON.stringify(results.audioContext)}`);
  for (const t of results.tests) console.log(`${name}\t${t.id}\tplays=${t.plays}\tsound=${t.sound}\t${t.note || ''}`);
  await browser.close();
}
