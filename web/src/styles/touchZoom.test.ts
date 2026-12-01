import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import { expect, test } from 'vitest';

/*
 * The installed app on a phone does not zoom or slide by accident.
 * - iOS zooms the page into a text field whose type is under 16 px and never zooms back: every
 *   field takes `--font-size-input`, 16 px on a touch screen or a phone's width.
 * - A double tap does not zoom the app's frame (`touch-action: manipulation` on #root); in the
 *   installed app a pinch does not either (pinchGuard.ts, and `pan-x pan-y` there).
 * - Nothing pans sideways (`overflow-x: clip` on #root, the last line behind the layout tests).
 * - The installed app's page does not bounce (`overscroll-behavior: none` on html and body).
 */

const SRC = join(import.meta.dirname, '..');

function read(path: string): string {
  return readFileSync(join(import.meta.dirname, path), 'utf8')
    .replaceAll('\r\n', '\n')
    .replace(/\/\*[\s\S]*?\*\//g, '');
}

function files(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return files(path);
    return entry.name.endsWith('.css') ? [path] : [];
  });
}

/** The body of the first block that opens with `opening`. */
function blockBody(css: string, opening: string): string {
  const at = css.indexOf(opening);
  if (at < 0) throw new Error(`no block: ${opening}`);
  const open = css.indexOf('{', at);
  let depth = 0;
  for (let i = open; i < css.length; i++) {
    if (css[i] === '{') depth++;
    if (css[i] === '}' && --depth === 0) return css.slice(open + 1, i);
  }
  throw new Error(`unclosed block: ${opening}`);
}

/** Every plain rule of a sheet, `@media` blocks opened: its selector and its declarations. */
function rules(css: string): { selector: string; body: string }[] {
  return [...css.matchAll(/([^{}@;]+)\{([^{}]*)\}/g)].map((m) => ({
    selector: (m[1] ?? '').trim(),
    body: m[2] ?? '',
  }));
}

function px(value: string | undefined): number {
  const match = /^(\d+(?:\.\d+)?)px$/.exec((value ?? '').trim());
  return match ? Number(match[1]) : NaN;
}

function tokenIn(body: string, name: string): string | undefined {
  return new RegExp(`${name}\\s*:\\s*([^;]+);`).exec(body)?.[1]?.trim();
}

test('a text field is 16 px on a touch screen and at a phone width, the body size on a desktop', () => {
  const tokens = read('./tokens.css');

  expect(tokenIn(blockBody(tokens, ':root'), '--font-size-input')).toBe('var(--font-size-md)');
  for (const query of ['@media (pointer: coarse)', '@media (max-width: 599px)']) {
    expect(
      sixteenOrMore(tokenIn(blockBody(tokens, query), '--font-size-input') ?? ''),
      `${query} sets --font-size-input to 16 px or more`,
    ).toBe(true);
  }
});

test('base.css gives every text field, text area and select the field size', () => {
  const base = rules(read('./base.css'));
  const sized = base.filter((rule) => /font-size:\s*var\(--font-size-input\)/.test(rule.body));
  const selectors = sized.map((rule) => rule.selector).join(',');

  expect(selectors).toMatch(/(^|,)\s*input\b/);
  expect(selectors).toMatch(/(^|,)\s*textarea\b/);
  expect(selectors).toMatch(/(^|,)\s*select\b/);
});

/** The subject of a selector (its last compound) is an input, a textarea or a select element. */
function namesAField(selector: string): boolean {
  return selector.split(',').some((part) => {
    const subject =
      part
        .trim()
        .split(/\s*[\s>+~]\s*(?![^(]*\))/)
        .pop() ?? '';
    return /^(input|textarea|select)\b/.test(subject);
  });
}

/** A size that is 16 px or more everywhere: a px value, or a token of :root that resolves to one. */
function sixteenOrMore(value: string): boolean {
  const root = blockBody(read('./tokens.css'), ':root');
  let at: string | undefined = value.trim();
  for (let hops = 0; at?.startsWith('var(') && hops < 5; hops++) {
    at = tokenIn(root, /^var\((--[\w-]+)\)$/.exec(at)?.[1] ?? '');
  }
  return px(at) >= 16;
}

test('no style sheet but base.css sets the type of a field: the touch size cannot be undone by a screen', () => {
  const offenders: string[] = [];
  for (const path of files(SRC)) {
    const file = relative(SRC, path).replaceAll('\\', '/');
    if (file === 'styles/base.css' || file === 'styles/tokens.css') continue;
    for (const rule of rules(read(relative(import.meta.dirname, path)))) {
      if (!namesAField(rule.selector)) continue;
      for (const m of rule.body.matchAll(/(?:^|;|\s)(font|font-size)\s*:\s*([^;]+);/g)) {
        const value = m[2]?.trim() ?? '';
        if (m[1] === 'font-size' && (value === 'var(--font-size-input)' || sixteenOrMore(value)))
          continue;
        offenders.push(`${file}: ${rule.selector} { ${m[1] ?? ''}: ${m[2]?.trim() ?? ''} }`);
      }
    }
  }

  expect(offenders).toEqual([]);
});

test('the frame does not zoom on a double tap and does not pan sideways', () => {
  // The first rule of #root alone, the one outside any @media.
  const root = rules(read('./base.css')).find((rule) => rule.selector === '#root')?.body;

  expect(root).toMatch(/touch-action:\s*manipulation;/);
  expect(root).toMatch(/overflow-x:\s*clip;/);
});

test('the installed app neither bounces nor pinches its frame', () => {
  const standalone = rules(blockBody(read('./base.css'), '@media (display-mode: standalone)'));
  const page = standalone.find((rule) => /^html,\s*body$/.test(rule.selector));
  const root = standalone.find((rule) => rule.selector === '#root');

  expect(page?.body).toMatch(/overscroll-behavior:\s*none;/);
  expect(root?.body).toMatch(/touch-action:\s*pan-x pan-y;/);
});
