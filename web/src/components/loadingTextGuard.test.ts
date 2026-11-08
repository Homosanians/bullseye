import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * Loading lives on the control (README rule 24):
 * no "Loading…", "Working it out…", "Counting…" or "Waiting for footage…" on screen. What is
 * there stays; past --motion-busy-delay the control that started the wait turns busy (`Button`
 * `waiting`); a first load shows nothing or its skeleton; a screen reader hears `aria-busy`.
 */

const SRC = resolve(import.meta.dirname, '..');

/**
 * Where such words are still allowed: by file (relative to `src/`), how many (never more), and
 * why. Not a place to add to. Each is a named state of a stream, a camera or a procedure that
 * can last, not a wait for an answer; the owner may overrule any of them.
 */
const ALLOWED: Readonly<Record<string, { count: number; why: string }>> = {
  'designSystem/DesignSystemPage.tsx': {
    count: 7,
    why: 'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
  },
  'screens/AdoptMany.tsx': {
    count: 2,
    why: "the status column of a batch adoption (Checking, Connecting): each camera's step in a job of many, beside Waiting, Adopted and Failed",
  },
  'screens/ptz/PtzSelfTest.tsx': {
    count: 1,
    why: 'the PTZ test the person started, in its own dialog, which says how long it runs (up to a minute)',
  },
  'screens/LiveTile.tsx': {
    count: 4,
    why: "the live picture's state badge (Catching up, Reconnecting, Waiting for camera, Connecting): the stream's health, which can last, not a wait on the page",
  },
  'screens/liveOptions.ts': { count: 1, why: 'the help text quoting the "Catching up…" badge' },
  'screens/devices/CameraEventsCard.tsx': {
    count: 2,
    why: "the camera's event path state (checking, reconnecting): a reading of the camera that can last",
  },
  'screens/devices/DeviceOverview.tsx': {
    count: 1,
    why: '"Waiting for its login": the camera\'s state until someone gives its login',
  },
  'screens/settings/Intelligence.tsx': {
    count: 1,
    why: '"Waiting for the stream": a camera\'s detection state, which can last',
  },
  'screens/ptz/PtzCalibrationPanel.tsx': {
    count: 5,
    why: 'the steps of a calibration the person started, which runs for minutes and says where it is',
  },
  'screens/events/NotificationsTab.tsx': {
    count: 2,
    why: 'TODO: owned by the Notifications tab work (2026-11-08); it moves its two "Loading…" lines there',
  },
};

/** "Loading", "Counting the last 24 h…", "Waiting for footage…": an -ing word with an ellipsis. */
const LOADING = /^\s*Loading\b|\bWaiting for\b|\b[A-Za-z]+ing\b[^…]*…/;

/** Every piece of text a source can render, with its line: JSX text, strings and templates. */
export function textsIn(source: string): { line: number; text: string }[] {
  const file = ts.createSourceFile(
    'x.tsx',
    source,
    ts.ScriptTarget.Latest,
    true,
    ts.ScriptKind.TSX,
  );
  const texts: { line: number; text: string }[] = [];
  const add = (node: ts.Node, text: string) =>
    texts.push({ line: file.getLineAndCharacterOfPosition(node.getStart(file)).line + 1, text });
  const visit = (node: ts.Node) => {
    if (ts.isImportDeclaration(node) || ts.isExportDeclaration(node)) return;
    if (ts.isJsxText(node)) add(node, node.text);
    else if (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node))
      add(node, node.text);
    else if (ts.isTemplateExpression(node)) {
      add(
        node,
        node.head.text + node.templateSpans.map((span) => `X${span.literal.text}`).join(''),
      );
    }
    ts.forEachChild(node, visit);
  };
  visit(file);
  return texts;
}

export function loadingTextsIn(source: string): number[] {
  return textsIn(source)
    .filter(({ text }) => LOADING.test(text))
    .map(({ line }) => line);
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

test('the guard finds a loading text (the old Events pane and filter preview)', () => {
  const old = `
    const words = loading ? 'Counting the last 24 h…' : null;
    export const Pane = () => <p>{search.status === 'loading' ? 'Loading…' : 'Choose an event to play it.'}</p>;
    const more = <Button>{busy ? \`Loading more \${noun}…\` : 'Load more'}</Button>;
    const label = 'Waiting for footage';`;
  expect(loadingTextsIn(old)).toEqual([2, 3, 4, 5]);
  // A menu's ellipsis, a comment and a name are not loading texts.
  expect(
    loadingTextsIn(`
      // Loading lives on the control.
      const a = [{ label: 'Add…' }, { label: 'Custom…' }, { label: 'All presets…' }];
      const isLoading = 'vendor/ObjectLeftNearTheLoadingBay';
      const b = <p>Show events that…</p>;`),
  ).toEqual([]);
});

test('no screen says it is loading: the wait lives on the control (rule 24)', () => {
  const found = sources(SRC)
    .map((path) => ({
      file: relative(SRC, path).replaceAll('\\', '/'),
      lines: loadingTextsIn(readFileSync(path, 'utf8')),
    }))
    .filter(({ file, lines }) => lines.length > (ALLOWED[file]?.count ?? 0))
    .map(({ file, lines }) => `${file}:${lines.join(',')}`);
  expect(found, 'keep what is on screen; Button `waiting`, a skeleton or nothing').toEqual([]);
});
