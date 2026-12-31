import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * An empty list is an `EmptyState` (patterns/feedback.md, Empty): a muted
 * icon, one plain line naming what is empty, no full stop, and at most one action. Never the bare
 * "No events yet." line: which list, since when, and what now?
 */

const SRC = resolve(import.meta.dirname, '..');

/**
 * Where a bare line is still allowed: by file (relative to `src/`) and the exact line (its spaces
 * run together), with why. Any other line, in that file or another, fails. Not a place to add to.
 */
const ALLOWED: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  'designSystem/DesignSystemPage.tsx': {
    'No events yet.':
      'the "Don\'t" specimen of the empty rule: the bare line drawn to show what not to do',
  },
  // A subscription's activity under its name: a fact, not a list.
  'screens/events/notificationRows.ts': {
    'Nothing sent yet': "a subscription's activity line (activityText): a fact, not a list",
    'None today': "a subscription's activity line (activityText): a fact, not a list",
  },
  // A picture box's words are not a list: why the zone editor has no picture, as "No footage" is.
  'screens/zones/useHomePicture.ts': {
    'No picture recorded at home yet. Refresh in a minute.':
      'no picture recorded at home yet: a state, with Refresh',
  },
  'screens/zones/ZoneEditor.tsx': {
    'No picture recorded yet. Refresh in a minute.':
      'no picture recorded yet: a state, with Refresh',
  },
  'screens/devices/CameraEventsCard.tsx': {
    'None yet': "a fact's value (Last event: None yet), not a list",
  },
  'screens/devices/DeviceOverview.tsx': {
    'No events yet': "a fact's value (a camera's last event), not a list",
  },
  'screens/devices/RelativeTime.tsx': {
    'No events yet': "a fact's value (a camera's last event), not a list",
  },
  // The words of an EmptyState, worked out before it (they depend on the filter or the camera).
  'feed/FeedPanel.tsx': {
    'Nothing from X yet': "the Feed's EmptyState words (feedEmptyWords)",
    'No detections yet': "the Feed's EmptyState words (feedEmptyWords)",
    'No detections from X yet': "the Feed's EmptyState words (feedEmptyWords)",
    'No events from these cameras yet': "the Feed's EmptyState words (feedEmptyWords)",
  },
  // The catalog holds the words, used by t() inside the Plates EmptyState.
  'i18n/generated/english.ts': {
    'No plates read yet': "the Plates screen's EmptyState words (plates.noReads)",
    'No filter checks the mode yet':
      "Settings › Modes' EmptyState words (modes.filtersNone, ModeFiltersCard)",
    'No token yet': "Settings › API's EmptyState words (accessTokens.none, ApiSection)",
    'No cameras yet':
      "the token form's EmptyState words, with no camera to choose (accessTokens.noCameras, TokenForm)",
    'No faces seen yet': "Recent sightings' EmptyState words (faces.noSightings, FaceSightings)",
    'No lists yet': "On a list's EmptyState words (filters.onList.none, ListsCard)",
    'No people you are shown yet':
      "the Person condition's EmptyState words (faces.conditionNoPeople, PersonCard)",
    'No one on this list yet': "a face list card's EmptyState words (faces.emptyList, ListCard)",
    'No vehicles on this list yet':
      "a plate list card's EmptyState words (plates.emptyList, ListCard)",
    'No one else is enrolled yet': "Identify's EmptyState words (faces.noOneToAddTo, WhoIsThis)",
    'No measurement yet.':
      "the Face coverage card's state before its first run, beside Run (faceCoverage.none): a fact, not a list",
  },
  'modules/faces/specimens.tsx': {
    'No one on this list yet': "the ListCard specimen's EmptyState words",
  },
  'screens/Logs.tsx': {
    'No events yet': "the Logs EmptyState's words (emptyText)",
    'No audit entries yet': "the Logs EmptyState's words (emptyText)",
  },
  // A filter group's own empty line (FilterGroup `empty`): no choices to filter by, not a list.
  'screens/search/SearchFilters.tsx': {
    'No events recorded yet': 'the Event type filter group with no types to choose from',
  },
  'screens/SettingsGallery.tsx': {
    'No tags yet': "a FilterGroup's empty line, in the gallery",
    'No events yet': "a camera's reading (Readings), in the gallery: not a list",
  },
};

/**
 * "No events yet.", "Nothing in Gate today", "No cameras yet": a "no" line that ends at its time,
 * with or without a full stop.
 */
const BARE = /^\s*(No|Nothing|None)\b[^.]*\b(yet|today)(\.(\s|$)|\s*$)/;

/** A text as the allow-list keys it: its spaces run together, trimmed. */
const squeezed = (text: string) => text.replace(/\s+/g, ' ').trim();

function insideEmptyState(node: ts.Node, file: ts.SourceFile): boolean {
  for (let up = node.parent as ts.Node | undefined; up !== undefined; up = up.parent) {
    if (ts.isJsxElement(up) && up.openingElement.tagName.getText(file) === 'EmptyState')
      return true;
  }
  return false;
}

/** Every bare empty line (1-based line, text) a source renders outside an `EmptyState`. */
export function bareEmptyTextsIn(source: string): { line: number; text: string }[] {
  const file = ts.createSourceFile(
    'x.tsx',
    source,
    ts.ScriptTarget.Latest,
    true,
    ts.ScriptKind.TSX,
  );
  const found: { line: number; text: string }[] = [];
  const visit = (node: ts.Node) => {
    let text: string | null = null;
    if (ts.isJsxText(node) || ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node))
      text = node.text;
    else if (ts.isTemplateExpression(node))
      text = node.head.text + node.templateSpans.map((span) => `X${span.literal.text}`).join('');
    if (text !== null && BARE.test(text) && !insideEmptyState(node, file))
      found.push({
        line: file.getLineAndCharacterOfPosition(node.getStart(file)).line + 1,
        text: squeezed(text),
      });
    ts.forEachChild(node, visit);
  };
  visit(file);
  return found;
}

/** The lines (1-based) of every bare empty line a source renders outside an `EmptyState`. */
export function bareEmptyLinesIn(source: string): number[] {
  return bareEmptyTextsIn(source).map(({ line }) => line);
}

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sources(path);
    return /\.tsx?$/.test(path) && !path.includes('.test.') && !path.endsWith('.d.ts')
      ? [path]
      : [];
  });
}

test('the guard finds a bare empty line (the old Logs and phone Alerts lines)', () => {
  const old = `
    const emptyText = tab === 'events' ? 'No events yet.' : 'No audit entries yet.';
    const strip = <p>{saved ? \`Nothing in \${savedName} today.\` : 'No alerts today.'}</p>;
    const clips = <p>No clips yet. Open a camera in Recordings.</p>;
    const bare = <p>No cameras yet</p>;`;
  expect(bareEmptyLinesIn(old)).toEqual([2, 2, 3, 3, 4, 5]);
  // A line in an EmptyState, and a "no" that does not end at its time, are not bare lines.
  expect(
    bareEmptyLinesIn(`
      const a = <EmptyState>{saved ? 'Nothing in Gate today' : 'No alerts today.'}</EmptyState>;
      const b = 'No events yet from this camera, ask again later';`),
  ).toEqual([]);
});

test('no list says it is empty in a bare line: an empty list is an EmptyState', () => {
  const found = sources(SRC).flatMap((path) => {
    const file = relative(SRC, path).replaceAll('\\', '/');
    const allowed = ALLOWED[file] ?? {};
    return bareEmptyTextsIn(readFileSync(path, 'utf8'))
      .filter(({ text }) => !Object.hasOwn(allowed, text))
      .map(({ line, text }) => `${file}:${String(line)} ${text}`);
  });
  expect(found, 'use EmptyState: an icon, one line with no full stop, one action').toEqual([]);
});

test('every allowed line is still there: a fixed one leaves the list', () => {
  const stale = Object.entries(ALLOWED).flatMap(([file, lines]) => {
    const texts = new Set(
      bareEmptyTextsIn(readFileSync(join(SRC, file), 'utf8')).map(({ text }) => text),
    );
    return Object.keys(lines)
      .filter((text) => !texts.has(text))
      .map((text) => `${file}: ${text}`);
  });
  expect(stale, 'remove the entry of a line that is gone').toEqual([]);
});
