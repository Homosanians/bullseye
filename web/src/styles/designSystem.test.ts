import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import { expect, test } from 'vitest';

/*
 * The design system's guard (design-system/README.md, "Checks"). Every style sheet of the app
 * takes its values from tokens.css: colours, type, motion, shadows, layers and radii. A literal
 * that has a token is a discrepancy; a literal with a reason goes in ALLOWED with that reason.
 */

const SRC = join(import.meta.dirname, '..');

function files(dir: string, ending: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return files(path, ending);
    return entry.name.endsWith(ending) ? [path] : [];
  });
}

const sheets = files(SRC, '.css').filter((path) => !path.endsWith('tokens.css'));

interface Declaration {
  file: string;
  property: string;
  value: string;
}

function declarations(path: string): Declaration[] {
  const css = readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
  const file = relative(SRC, path).replaceAll('\\', '/');
  return [...css.matchAll(/([a-z-]+)\s*:\s*([^;{}]+);/g)].map((m) => ({
    file,
    property: m[1] ?? '',
    value: (m[2] ?? '').replace(/\s+/g, ' ').trim(),
  }));
}

const all = sheets.flatMap(declarations);

/** Literals with a reason. Keep this list short: a new entry needs one. */
const ALLOWED: { file: string; value: string; why: string }[] = [
  {
    file: 'screens/ptz/ptz.module.css',
    value: 'ptz-target 900ms ease-out forwards',
    why: 'the click-to-move ring is one shrinking mark, timed to read as a click, not a UI motion',
  },
];

function allowed(d: Declaration): boolean {
  return ALLOWED.some((a) => a.file === d.file && d.value.includes(a.value));
}

function report(found: Declaration[]): string[] {
  return found.filter((d) => !allowed(d)).map((d) => `${d.file}: ${d.property}: ${d.value}`);
}

test('no style sheet writes a colour of its own: colours come from the tokens', () => {
  const colour = /#[0-9a-f]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklch)\(/i;
  expect(report(all.filter((d) => !d.property.startsWith('--') && colour.test(d.value)))).toEqual(
    [],
  );
});

test('font sizes, line heights of text and weights come from the type tokens', () => {
  const found = all.filter(
    (d) =>
      (d.property === 'font-size' && /\d(px|rem|pt)\b/.test(d.value)) ||
      (d.property === 'font-weight' && /^\d+$/.test(d.value)),
  );
  expect(report(found)).toEqual([]);
});

test('every transition and animation takes its duration from a motion token', () => {
  const found = all.filter(
    (d) =>
      /^(transition|animation)(-duration)?$/.test(d.property) &&
      // A literal length of time other than 0 (a 0s delay is an instant switch, not a motion).
      /(^|[\s,(])(?!0m?s\b)\d*\.?\d+m?s\b/.test(d.value),
  );
  expect(report(found)).toEqual([]);
});

test('a soft shadow is a shadow token; only rings and inset edges are written out', () => {
  const found = all.filter((d) => {
    if (d.property !== 'box-shadow' || d.value.includes('var(--shadow-')) return false;
    // Each shadow of the list: a blur (the third length) above 0 makes it a soft shadow.
    return d.value.split(/,(?![^(]*\))/).some((shadow) => {
      const lengths = shadow
        .replace(/var\([^)]*\)|color-mix\([^)]*\)/g, '')
        .match(/-?\d*\.?\d+px|\b0\b/g);
      return lengths !== null && lengths.length >= 3 && !/^0(px)?$/.test(lengths[2] ?? '0');
    });
  });
  expect(report(found)).toEqual([]);
});

test('anything that lies over the page takes a layer token; small numbers stay local', () => {
  const found = all.filter(
    (d) => d.property === 'z-index' && /^\d+$/.test(d.value) && Number(d.value) >= 20,
  );
  expect(report(found)).toEqual([]);
});

test('a corner radius is a radius token (0, 50 % and hairline 1 to 2 px marks aside)', () => {
  const found = all.filter(
    (d) =>
      d.property.startsWith('border') &&
      d.property.endsWith('radius') &&
      d.value.split(' ').some((part) => /^\d+px$/.test(part) && Number.parseInt(part, 10) > 2),
  );
  expect(report(found)).toEqual([]);
});

test('every custom property a style sheet reads is declared somewhere', () => {
  const tokens = readFileSync(join(SRC, 'styles', 'tokens.css'), 'utf8');
  const sources = [
    tokens,
    ...sheets.map((path) => readFileSync(path, 'utf8')),
    // Screens set some properties inline (style={{ '--tile-width': … }}).
    ...files(SRC, '.tsx').map((path) => readFileSync(path, 'utf8')),
    ...files(SRC, '.ts').map((path) => readFileSync(path, 'utf8')),
  ].join('\n');
  const declared = new Set([
    ...[...sources.matchAll(/(--[\w-]+)\s*:/g)].map((m) => m[1]),
    ...[...sources.matchAll(/['"`](--[\w-]+)['"`]/g)].map((m) => m[1]),
  ]);
  const unknown = new Set<string>();
  for (const path of sheets) {
    const css = readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
    for (const m of css.matchAll(/var\(\s*(--[\w-]+)\s*([,)])/g)) {
      // A var() with a fallback may name a property that is set only sometimes.
      if (m[2] === ',' || declared.has(m[1])) continue;
      unknown.add(`${relative(SRC, path).replaceAll('\\', '/')}: ${m[1] ?? ''}`);
    }
  }
  expect([...unknown]).toEqual([]);
});

/** Spacing written out before this guard; each one is a component's optical alignment, kept until it is redone on tokens. */
const SPACING_KNOWN = [
  'components/SplitControl.module.css: margin: -16px',
  'components/SplitControl.module.css: margin-top: -14px',
  'screens/ptz/ptz.module.css: margin: -22px',
  'screens/search/search.module.css: inset: calc(50% - 4px)',
];

test('spacing comes from the space tokens: no margin, padding, gap or inset of 3 px or more written out', () => {
  const spacing = /^(margin|padding|gap|row-gap|column-gap|inset)(-[a-z-]+)?$/;
  const found = all
    .filter((d) => spacing.test(d.property))
    .filter((d) =>
      /(^|[^a-z0-9.-])-?([3-9]|[1-9]\d+)(\.\d+)?(px|rem|em)/.test(
        d.value.replace(/env\([^)]*\)/g, ''),
      ),
    )
    .map((d) => `${d.file}: ${d.property}: ${d.value}`)
    .filter((line) => !SPACING_KNOWN.some((known) => line.startsWith(known)));
  expect(found).toEqual([]);
});

/** Hairlines written out before this guard, in files an open change owns; each goes with it. */
const HAIRLINE_KNOWN = [
  // Faces' correction PR (#562) rewrites this sheet; its three hairlines move to the token there.
  'modules/faces/faces.module.css: border-top: 1px solid var(--color-border)',
  'modules/faces/faces.module.css: border: 1px solid var(--color-border)',
];

test('a hairline is --border-width: no border written as 1px', () => {
  const found = all
    .filter((d) =>
      /^border(-(top|right|bottom|left|block|inline)(-(start|end))?)?$/.test(d.property),
    )
    .filter((d) => /(^|\s)1px\s+(solid|dashed|dotted)\b/.test(d.value))
    .map((d) => `${d.file}: ${d.property}: ${d.value}`)
    .filter((line) => !HAIRLINE_KNOWN.includes(line));
  expect(found).toEqual([]);
});

/**
 * 44 px written out that is not a finger's target, or sits in a sheet an open change owns.
 * Keep it short: a new entry needs its reason.
 */
const TOUCH_KNOWN = [
  // A toast's row height: a layout height, not a target (Toast.module.css says so).
  'components/Toast.module.css: min-height: 44px',
  // The click-to-move ring: a mark drawn where the picture was clicked; it takes no pointer.
  'screens/ptz/ptz.module.css: width: 44px',
  'screens/ptz/ptz.module.css: height: 44px',
  // The timeline's note box and the badge beside the stage's corner button: #565, #568 and #569
  // all edit screens.module.css; these move to tokens after them.
  'screens/screens.module.css: min-height: 44px',
  'screens/screens.module.css: right: calc(44px + var(--space-1))',
  'screens/screens.module.css: max-width: calc(100% - 44px - 2 * var(--space-1))',
  // The scroller's event marks: #561 edits this sheet; its two targets move to the token after it.
  'screens/timeline/eventMarks.module.css: width: 44px',
  'screens/timeline/eventMarks.module.css: height: 44px',
];

test('a finger-sized target is --size-touch-target: no 44 px written out', () => {
  const found = all
    .filter((d) => /(^|[^\d.])44px\b/.test(d.value))
    .map((d) => `${d.file}: ${d.property}: ${d.value}`)
    .filter((line) => !TOUCH_KNOWN.includes(line));
  expect(found).toEqual([]);
});

/**
 * The control a selector ends in, when it is named bare inside something else: `.chips button`,
 * `.actions > a`, `.scope [role='combobox']`. What a `:not()` leaves out does not name it.
 */
const INNER_CONTROL =
  /[\s>+~](?:(?:a|button|input|label|select)(?![\w-])|\[role=['"]?(?:button|combobox|tab)['"]?\]|:(?:is|where)\([^)]*\b(?:a|button|input|label|select)\b[^)]*\))[^\s>+~.]*$/;

/** The rules of a sheet that give a control inside something else a finger's size. */
function innerControlsSizedForAFinger(css: string): string[] {
  const rules = css
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .matchAll(/(?<selectors>[^{};]+)\{(?<body>[^{}]*)\}/g);
  return [...rules].flatMap(({ groups }) => {
    const sizes = [
      ...(groups?.body ?? '').matchAll(
        /(?:^|[;\s])((?:min-|max-)?(?:width|height|inline-size|block-size)\s*:[^;]*var\(--size-(?:touch(?:-target)?|control)\)[^;]*)/g,
      ),
    ].map((m) => (m[1] ?? '').replace(/\s+/g, ' ').trim());
    if (sizes.length === 0) return [];
    return (groups?.selectors ?? '')
      .split(/,(?![^(]*\))/)
      .map((selector) => selector.replace(/\s+/g, ' ').trim())
      .filter((selector) => INNER_CONTROL.test(selector.replace(/:not\([^)]*\)/g, '')))
      .map((selector) => `${selector} { ${sizes.join('; ')} }`);
  });
}

/** Keep it short: a new entry needs its reason. */
const INNER_CONTROL_KNOWN = [
  // A field the page draws itself, with no component inside it: the class names its plain input.
  'screens/cases/cases.module.css: .savedText input:not(.titleInput) { min-height: var(--size-control) }',
  // The row where modules put an event's actions: a module's own link is no smaller than a button.
  'screens/events/events.module.css: .eventsDetailsActions > a { min-height: var(--size-control) }',
  'screens/events/events.module.css: .eventsDetailsActions > button { min-height: var(--size-control) }',
  // A phone sheet's rows of ticks: the whole row is the tick's target. To move into the list itself.
  'screens/events/events.module.css: .eventsSheetBody li label { min-height: var(--size-touch) }',
  'screens/logs.module.css: .logSheet li label { min-height: var(--size-touch) }',
  // A chip that is a glyph alone is a square: only its width, never past its own box.
  'screens/screens.module.css: .scrollerPhoneKinds > button { min-width: var(--size-control) }',
  // The one link of the page that is not there: a plain link, no component's.
  'screens/screens.module.css: .notFound a { min-height: var(--size-touch) }',
  // The stacked choices of a user's rights on a phone. To become SegmentedControl's own way to stack.
  'screens/settings/users.module.css: .touchSeg.touchSeg > label { height: var(--size-touch) }',
  // The design system draws a chip as it is on touch, for a reader with a mouse.
  'designSystem/designSystem.module.css: .chipTouch button { width: var(--size-touch-target) }',
  // Its own "Don't" for this rule.
  'designSystem/designSystem.module.css: .chipStretched button { min-width: var(--size-touch); min-height: var(--size-touch) }',
  // The "⋯" of a phone's control bar: every item of that bar is --size-touch, a little more than a
  // control, and this one is redrawn whole as an item of the bar, not stretched.
  'screens/screens.module.css: .stageMore.stageMore > button { width: var(--size-touch); height: var(--size-touch) }',
];

/**
 * A shared component gives its own button a finger's target (foundations.md, Sizes). A screen that
 * stretches it from outside moves what it cannot see: the chip's remove button hung over the
 * camera's name, the select's words were cut.
 */
test('no screen sizes the button inside a shared component for a finger: the component does', () => {
  const found = sheets
    .map((path) => ({ path, file: relative(SRC, path).replaceAll('\\', '/') }))
    .filter(({ file }) => !file.startsWith('components/'))
    .flatMap(({ path, file }) =>
      innerControlsSizedForAFinger(readFileSync(path, 'utf8')).map((rule) => `${file}: ${rule}`),
    )
    .filter((line) => !INNER_CONTROL_KNOWN.includes(line));
  expect(found).toEqual([]);
});

test('the check sees an inner control in a list, behind a combinator and inside a media query', () => {
  const sizes = '{ min-height: var(--size-touch-target); }';
  const seen = (css: string) => innerControlsSizedForAFinger(css).length;
  expect(seen(`.chips button ${sizes}`)).toBe(1);
  expect(seen(`.chips > button:hover ${sizes}`)).toBe(1);
  expect(seen(`.scope [role='combobox'] ${sizes}`)).toBe(1);
  expect(seen(`.caption :is(a, button) ${sizes}`)).toBe(1);
  expect(seen(`.actions > a ${sizes}`)).toBe(1);
  expect(seen(`.segments > label ${sizes}`)).toBe(1);
  expect(seen(`.bar [role='tab'] ${sizes}`)).toBe(1);
  expect(seen(`.chips button:not(.own) ${sizes}`)).toBe(1);
  expect(seen('.chips button { height: var(--size-control); }')).toBe(1);
  expect(seen(`@media (pointer: coarse) { .own,\n  .tabs button ${sizes} }`)).toBe(1);
  // A screen's own class, an element that is the class itself, and a rule that sizes nothing.
  expect(seen(`.own ${sizes}`)).toBe(0);
  expect(seen(`.list button.own ${sizes}`)).toBe(0);
  expect(seen('.overlay button { pointer-events: auto; }')).toBe(0);
});

/**
 * Counts named like one that are not a count after a title or at a row's end: a badge, a readout,
 * a chip's figure, a sentence. Keep it short: a new entry needs its reason.
 */
const COUNT_KNOWN = [
  // A badge over a face tile's picture.
  'modules/faces/faces.module.css: .faceTileCount',
  // A badge on the Sort & filter button: how many filters are set.
  'screens/devices/devices.module.css: .toolsCount',
  // The Live card's large figures of the cameras in each state (a readout).
  'screens/screens.module.css: .cardStateCount',
  // The bold figure inside an alert chip.
  'screens/screens.module.css: .alertChipCount',
  // How many filters are set, on the Logs filter button.
  'screens/logs.module.css: .logFilterCount',
  // The figure in a timeline pill that folds several events.
  'screens/timeline/eventMarks.module.css: .foldCount',
  // The skeleton in the place of the count over the results.
  'screens/search/search.module.css: .skeletonCount',
  // A spoken sentence over the settings search's results, not a count after a title.
  'screens/settings/settings.module.css: .resultCount',
  // A sentence under the time zone search.
  'screens/settings/time.module.css: .zoneCount',
];

const components = files(SRC, '.tsx')
  .filter((path) => !path.includes('.test.'))
  .map((path) => readFileSync(path, 'utf8'));

/** Every element the class is put on is a `Count`: the class only places the part's figure. */
function placesCount(name: string): boolean {
  const on = new RegExp(`className=\\{(?:cx\\()?\\w+\\.${name}\\b`, 'g');
  const onCount = new RegExp(`<Count\\b[^<>]*className=\\{\\w+\\.${name}\\}`, 'g');
  const uses = components.reduce((sum, text) => sum + (text.match(on)?.length ?? 0), 0);
  const counts = components.reduce((sum, text) => sum + (text.match(onCount)?.length ?? 0), 0);
  return uses > 0 && uses === counts;
}

/**
 * A count beside a title is drawn by one part, `TitleCount`, and a row's count by its figure,
 * `Count` (design-system/components.md): "Cameras 10", "Results 50+". A sheet with its own class
 * named like a count (`.count`, `.listCount`, `.camerasCount`) is a screen drawing it again, in its
 * own grey and weight (the audit's "Cameras (10)" beside "Users 3"). A host's class that only places
 * a `Count` (the row's end) passes.
 */
test('a title count is TitleCount: no other style sheet has a class named like a count', () => {
  const found = sheets
    .filter((path) => !path.endsWith('TitleCount.module.css'))
    .flatMap((path) => {
      const css = readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
      const file = relative(SRC, path).replaceAll('\\', '/');
      // "Account" is no count.
      const names = [...css.matchAll(/\.(\w*(?<!c)[cC]ount)(?![\w-])/g)].map((m) => m[1] ?? '');
      return [...new Set(names)].map((name) => ({ file, name }));
    })
    .filter(({ file, name }) => !COUNT_KNOWN.includes(`${file}: .${name}`) && !placesCount(name))
    .map(({ file, name }) => `${file}: .${name}`);
  expect(found).toEqual([]);
});

/*
 * The charts whose areas are piled on each other: parts of one total, and nothing else. Measures of different things (two
 * devices, reads and writes, skipped and dropped) are each read from zero, or a zero is drawn high up on another's back.
 */
const STACKED_CHARTS: Record<string, number> = {
  // CPU by who uses it, and memory: used and cache.
  'screens/system/Charts.tsx': 2,
};

test('only charts of the parts of one total are stacked', () => {
  const found: Record<string, number> = {};
  for (const path of files(join(SRC, 'screens'), '.tsx').filter(
    (each) => !each.endsWith('.test.tsx'),
  )) {
    const text = readFileSync(path, 'utf8');
    if (!text.includes('TimeChart')) continue;
    const count = [...text.matchAll(/stacked: true|<TimeChart(?:(?!\/>)[^])*?\sstacked(?=[\s/>])/g)]
      .length;
    if (count > 0) found[relative(SRC, path).replaceAll('\\', '/')] = count;
  }
  expect(found).toEqual(STACKED_CHARTS);
});

/**
 * One radius per surface kind (foundations.md, Radii): what groups or floats takes
 * --radius-card, a control, tile, thumbnail or chip takes --radius-control. Listed per class.
 */
const CARD_SURFACES: { file: string; selector: string }[] = [
  { file: 'components/Card.module.css', selector: '.card' },
  { file: 'components/Modal.module.css', selector: '.modal' },
  { file: 'components/Toast.module.css', selector: '.toast' },
  { file: 'components/ListMenu.module.css', selector: '.menu' },
  { file: 'components/Callout.module.css', selector: '.callout' },
  { file: 'components/ChartTooltip.module.css', selector: '.tooltip' },
  { file: 'components/SettingRow.module.css', selector: '.group' },
  { file: 'components/SettingRow.module.css', selector: '.choicePopover' },
];

function radiusOf(file: string, selector: string): string | undefined {
  const css = readFileSync(join(SRC, file), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
  const start = `\n${css}`.indexOf(`\n${selector} {`);
  if (start < 0) return undefined;
  const block = css.slice(start, css.indexOf('}', start));
  return /border-radius:\s*([^;]+);/.exec(block)?.[1]?.trim();
}

test('a surface that groups or floats takes --radius-card, never --radius-control', () => {
  const found = CARD_SURFACES.filter(
    (s) => radiusOf(s.file, s.selector) !== 'var(--radius-card)',
  ).map((s) => `${s.file}: ${s.selector}: ${radiusOf(s.file, s.selector) ?? 'no radius'}`);
  expect(found).toEqual([]);
});
