import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import { expect, test } from 'vitest';

/*
 * The installed app on a phone does not zoom or slide by accident.
 * - iOS zooms the page into a text field whose type is under 16 px and never zooms back: every
 *   field takes `--font-size-input`, 16 px on a touch screen or a phone's width.
 * - A double tap does not zoom the page (`touch-action: manipulation` on html, so the dialogs and
 *   sheets drawn on body are held too); in the installed app a pinch does not either
 *   (pinchGuard.ts, and `pan-x pan-y` on html there).
 * - Nothing pans sideways (`overflow-x: clip` on #root, the last line behind the layout tests).
 * - The installed app's page does not bounce (`overscroll-behavior: none` on html and body).
 */

const SRC = join(import.meta.dirname, '..');

function read(path: string): string {
  return readFileSync(join(import.meta.dirname, path), 'utf8')
    .replaceAll('\r\n', '\n')
    .replace(/\/\*[\s\S]*?\*\//g, '');
}

function filesEnding(dir: string, ending: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return filesEnding(path, ending);
    return entry.name.endsWith(ending) && !entry.name.includes('.test.') ? [path] : [];
  });
}

const fileName = (path: string) => relative(SRC, path).replaceAll('\\', '/');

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

/** A size that is 16 px or more everywhere: a px value, or a token of :root that resolves to one. */
function sixteenOrMore(value: string): boolean {
  const root = blockBody(read('./tokens.css'), ':root');
  let at: string | undefined = value.trim();
  for (let hops = 0; at?.startsWith('var(') && hops < 5; hops++) {
    at = tokenIn(root, /^var\((--[\w-]+)\)$/.exec(at)?.[1] ?? '');
  }
  return px(at) >= 16;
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

/** Every text field element written in the app's TSX: its tag's text up to its end, and its file. */
function fieldTags(): { file: string; tag: string }[] {
  return filesEnding(SRC, '.tsx').flatMap((path) =>
    [...readFileSync(path, 'utf8').matchAll(/<(input|textarea|select)\b[\s\S]*?\/>/g)]
      .map((m) => m[0])
      .filter((tag) => !/type="(checkbox|radio|range|file|hidden)"/.test(tag))
      .map((tag) => ({ file: fileName(path), tag })),
  );
}

/**
 * The components that hand their `className` to the field itself: `className={className}` on it,
 * or a spread of an object that holds `className` (SavedText's `common`). A component that puts
 * its `className` on the box around its field (TextInput) does not: the field's own size is set
 * on the element by base.css, whatever its box says.
 */
function forwardingComponents(): string[] {
  const names = new Set<string>();
  for (const { file, tag } of fieldTags()) {
    const text = readFileSync(join(SRC, file), 'utf8');
    const spreads = [...tag.matchAll(/\{\.\.\.(\w+)\}/g)].map((m) => m[1] ?? '');
    const forwards =
      /className=\{className\}/.test(tag) ||
      spreads.some((name) => new RegExp(`const ${name} = \\{[^}]*\\bclassName\\b`).test(text));
    if (!forwards) continue;
    for (const m of text.matchAll(/export function (\w+)/g)) names.add(m[1] ?? '');
  }
  return [...names];
}

/** The classes a field can carry: on its own tag, or given to a component that forwards them. */
function fieldClasses(): Set<string> {
  const classes = new Set<string>();
  const add = (text: string) => {
    for (const m of text.matchAll(/styles\.(\w+)/g)) classes.add(m[1] ?? '');
  };
  for (const { tag } of fieldTags()) add(tag);
  const forwarding = forwardingComponents();
  for (const path of filesEnding(SRC, '.tsx')) {
    const text = readFileSync(path, 'utf8');
    for (const name of forwarding) {
      for (const m of text.matchAll(new RegExp(`<${name}\\b[^>]*?className=\\{([^}]*)\\}`, 'g'))) {
        add(m[1] ?? '');
      }
    }
  }
  return classes;
}

/** The last compound of each part of a selector, its pseudo-classes' arguments left out. */
function subjects(selector: string): string[] {
  return selector.split(',').map((part) =>
    (
      part
        .trim()
        .split(/\s*[\s>+~]\s*(?![^(]*\))/)
        .pop() ?? ''
    ).replace(/\([^)]*\)/g, ''),
  );
}

/** The subject of a selector is a field: an input, textarea or select, or a field's class. */
function namesAField(selector: string, classes: Set<string>): boolean {
  return subjects(selector).some(
    (subject) =>
      /^(input|textarea|select)\b/.test(subject) ||
      [...subject.matchAll(/\.([\w-]+)/g)].some((m) => classes.has(m[1] ?? '')),
  );
}

/** What a rule leaves as its element's size, when it is under 16 px: the last `font` or `font-size`. */
function smallType(body: string): string | null {
  const last = [...body.matchAll(/(?:^|;|\s)(font|font-size)\s*:\s*([^;]+);/g)].at(-1);
  if (!last) return null;
  const value = last[2]?.trim() ?? '';
  if (last[1] === 'font-size') {
    return value === 'var(--font-size-input)' || sixteenOrMore(value)
      ? null
      : `font-size: ${value}`;
  }
  // The shorthand sets the size too: the word before the family (and an optional /line-height).
  const size = /(\S+?)(?:\/\S+)?\s+\S+$/.exec(value)?.[1] ?? '';
  return sixteenOrMore(size) ? null : `font: ${value}`;
}

test('no style sheet but base.css sets a field under 16 px, by its element or by its class', () => {
  const classes = fieldClasses();
  // A case's title is a field whose class SavedText forwards: the scan must reach it.
  expect(classes.has('titleInput')).toBe(true);

  const offenders: string[] = [];
  for (const path of filesEnding(SRC, '.css')) {
    const file = fileName(path);
    if (file === 'styles/base.css' || file === 'styles/tokens.css') continue;
    for (const rule of rules(read(relative(import.meta.dirname, path)))) {
      if (!namesAField(rule.selector, classes)) continue;
      const small = smallType(rule.body);
      if (small) offenders.push(`${file}: ${rule.selector} { ${small} }`);
    }
  }

  expect(offenders).toEqual([]);
});

test('no field sets its type in an inline style', () => {
  const inline = fieldTags().filter(({ tag }) => /style=\{[\s\S]*?\bfont(Size)?\s*:/.test(tag));

  expect(inline.map(({ file }) => file)).toEqual([]);
});

test('the page takes no double-tap zoom, the dialogs on body too, and the frame does not pan sideways', () => {
  // The first rules of html alone and #root alone: the ones outside any @media.
  const all = rules(read('./base.css'));
  const html = all.find((rule) => rule.selector === 'html')?.body;
  const root = all.find((rule) => rule.selector === '#root')?.body;

  expect(html).toMatch(/touch-action:\s*manipulation;/);
  expect(root).toMatch(/overflow-x:\s*clip;/);
});

test('the installed app neither bounces nor pinches, the dialogs on body too', () => {
  const standalone = rules(blockBody(read('./base.css'), '@media (display-mode: standalone)'));
  const page = standalone.find((rule) => /^html,\s*body$/.test(rule.selector));
  const html = standalone.find((rule) => rule.selector === 'html');

  expect(page?.body).toMatch(/overscroll-behavior:\s*none;/);
  expect(html?.body).toMatch(/touch-action:\s*pan-x pan-y;/);
});
