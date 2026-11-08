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
 * Where a bare line is still allowed: by file (relative to `src/`), how many (never more), and
 * why. Not a place to add to.
 */
const ALLOWED: Readonly<Record<string, { count: number; why: string }>> = {
  'designSystem/DesignSystemPage.tsx': {
    count: 1,
    why: 'the "Don\'t" specimen of the empty rule: the bare line drawn to show what not to do',
  },
  'screens/events/NotificationsTab.tsx': {
    count: 3,
    why: 'TODO: owned by the Notifications tab work (2026-11-08); it moves its empty lines there',
  },
  // A picture box's words are not a list: why the zone editor has no picture, as "No footage" is.
  'screens/zones/useHomePicture.ts': {
    count: 1,
    why: 'no picture recorded at home yet: a state, with Refresh',
  },
  'screens/zones/ZoneEditor.tsx': {
    count: 1,
    why: 'no picture recorded yet: a state, with Refresh',
  },
};

/** "No events yet.", "Nothing in Gate today.": a "no" line with a full stop after its time. */
const BARE = /^\s*(No|Nothing|None)\b[^.]*\b(yet|today)\.(\s|$)/;

function insideEmptyState(node: ts.Node, file: ts.SourceFile): boolean {
  for (let up = node.parent as ts.Node | undefined; up !== undefined; up = up.parent) {
    if (ts.isJsxElement(up) && up.openingElement.tagName.getText(file) === 'EmptyState')
      return true;
  }
  return false;
}

/** The lines (1-based) of every bare empty line a source renders outside an `EmptyState`. */
export function bareEmptyLinesIn(source: string): number[] {
  const file = ts.createSourceFile(
    'x.tsx',
    source,
    ts.ScriptTarget.Latest,
    true,
    ts.ScriptKind.TSX,
  );
  const lines: number[] = [];
  const visit = (node: ts.Node) => {
    let text: string | null = null;
    if (ts.isJsxText(node) || ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node))
      text = node.text;
    else if (ts.isTemplateExpression(node))
      text = node.head.text + node.templateSpans.map((span) => `X${span.literal.text}`).join('');
    if (text !== null && BARE.test(text) && !insideEmptyState(node, file))
      lines.push(file.getLineAndCharacterOfPosition(node.getStart(file)).line + 1);
    ts.forEachChild(node, visit);
  };
  visit(file);
  return lines;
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
    const clips = <p>No clips yet. Open a camera in Recordings.</p>;`;
  expect(bareEmptyLinesIn(old)).toEqual([2, 2, 3, 3, 4]);
  // A value with no full stop, and a line in an EmptyState, are not bare lines.
  expect(
    bareEmptyLinesIn(`
      const reading = 'No events yet';
      const a = <EmptyState>{saved ? 'Nothing in Gate today' : 'No alerts today.'}</EmptyState>;`),
  ).toEqual([]);
});

test('no list says it is empty in a bare line: an empty list is an EmptyState', () => {
  const found = sources(SRC)
    .map((path) => ({
      file: relative(SRC, path).replaceAll('\\', '/'),
      lines: bareEmptyLinesIn(readFileSync(path, 'utf8')),
    }))
    .filter(({ file, lines }) => lines.length > (ALLOWED[file]?.count ?? 0))
    .map(({ file, lines }) => `${file}:${lines.join(',')}`);
  expect(found, 'use EmptyState: an icon, one line with no full stop, one action').toEqual([]);
});
