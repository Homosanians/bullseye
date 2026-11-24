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
 * Where such words are still allowed: by file (relative to `src/`) and the exact text (its spaces
 * run together), with why. Any other text, in that file or another, fails. Not a place to add to.
 * Each is a named state of a stream, a camera or a procedure that can last, not a wait for an
 * answer; the owner may overrule any of them.
 */
const ALLOWED: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  'designSystem/DesignSystemPage.tsx': {
    "Bare paragraphs, one under another ('Camera Dune: yes.'), a sentence of the filter that cannot say what did not match, and 'Working it out…' while it loads (the approved panel).":
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    'Working it out…':
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    'Loading lives on the control':
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    "'Loading…' under the player's picture each time the event, the quality or the position changed.":
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    'Loading…':
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    "The button's words swapped for what it is doing ('Exporting…', 'Applying…', 'Loading more events…'): the button changes width and says a wait in words.":
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
    '[ Exporting… ]':
      'rule 24\'s own title and the "Don\'t" specimens of rule 24 and the filter panel: the words quoted to show what not to do',
  },
  'screens/AdoptMany.tsx': {
    'Checking…': "a camera's step in a batch adoption, beside Waiting, Adopted and Failed",
    'Connecting…': "a camera's step in a batch adoption, beside Waiting, Adopted and Failed",
  },
  // The connection bar's words (patterns/feedback.md, Connection):
  // the box restarting, which can last, not a wait for an answer on the page.
  'i18n/generated/english.ts': {
    'Reconnecting to Bullseye…':
      "the connection bar (connection.reconnecting): the box's state while it restarts, which can last",
    // An analysis replay before its first footage (honest progress, never "did
    // not start" after a minute): what the AI host says it waits for, which can last a minute.
    'Waiting for the detector':
      'a running replay held back by live cameras on a saturated detector (analysisReplay.panel.waitingDetector)',
    'Loading model {model}':
      "a running replay's own model loading on the AI host, which can take a minute on a weak CPU (analysisReplay.panel.loadingModel)",
  },
  'screens/LiveTile.tsx': {
    'Catching up…':
      "the live picture's state badge: the stream's health, which can last, not a wait on the page",
    'Reconnecting…':
      "the live picture's state badge: the stream's health, which can last, not a wait on the page",
    'Waiting for camera':
      "the live picture's state badge: the stream's health, which can last, not a wait on the page",
    'Connecting…':
      "the live picture's state badge: the stream's health, which can last, not a wait on the page",
  },
  'screens/liveOptions.ts': {
    'Dim the picture while a picture is catching up or holding a frame, so that a frozen frame is not taken for the present. Off: the picture keeps its full brightness and only the status label says "Catching up…".':
      'the help text quoting the "Catching up…" badge',
  },
  'screens/devices/CameraEventsCard.tsx': {
    'Reconnecting…':
      "the camera's event path once found, failing and subscribing again: a reading that can last",
  },
  'screens/devices/DeviceOverview.tsx': {
    'Waiting for its login': "the camera's state until someone gives its login",
  },
  'screens/settings/Intelligence.tsx': {
    'Waiting for the stream': "a camera's detection state, which can last",
  },
  'screens/ptz/PtzCalibrationPanel.tsx': {
    'Getting the camera ready…':
      'a step of a calibration the person started, which runs for minutes and says where it is',
    'Measuring the turn from the video…':
      'a step of a calibration the person started, which runs for minutes and says where it is',
    'Fine measurement, turning X…':
      'a step of a calibration the person started, which runs for minutes and says where it is',
    'Turning the camera back…':
      'a step of a calibration the person started, which runs for minutes and says where it is',
  },
};

/**
 * A wait in words: "Loading", "Waiting for footage", "Please wait", or an -ing word with an
 * ellipsis after it, one character or three dots ("Counting the last 24 h…", "Exporting...").
 * Three dots right after a letter, never a spread (`...rest`); a menu's "Add…" has no -ing word.
 */
const LOADING =
  /^\s*Loading\b|\bWaiting for\b|\bPlease wait\b|\bOne moment\b|\b[A-Za-z]+ing\b[^…]*(?:…|(?<=[A-Za-z])\.\.\.(?=\s|$))/;

/** A text as the allow-list keys it: its spaces run together, trimmed. */
const squeezed = (text: string) => text.replace(/\s+/g, ' ').trim();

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

/** Every loading text (1-based line, text with its spaces run together) a source renders. */
export function loadingTextsWithWordsIn(source: string): { line: number; text: string }[] {
  return textsIn(source)
    .filter(({ text }) => LOADING.test(text))
    .map(({ line, text }) => ({ line, text: squeezed(text) }));
}

export function loadingTextsIn(source: string): number[] {
  return loadingTextsWithWordsIn(source).map(({ line }) => line);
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
    const label = 'Waiting for footage';
    const run = <Status>Testing the camera...</Status>;
    const hold = 'Please wait';`;
  expect(loadingTextsIn(old)).toEqual([2, 3, 4, 5, 6, 7]);
  // A menu's ellipsis, a spread, a comment and a name are not loading texts.
  expect(
    loadingTextsIn(`
      // Loading lives on the control.
      const a = [{ label: 'Add…' }, { label: 'Custom…' }, { label: 'All presets…' }];
      const isLoading = 'vendor/ObjectLeftNearTheLoadingBay';
      const b = <p>Show events that…</p>;
      const c = \`const known = [...TRIGGERS, ...RULES];\`;`),
  ).toEqual([]);
});

test('no screen says it is loading: the wait lives on the control (rule 24)', () => {
  const found = sources(SRC).flatMap((path) => {
    const file = relative(SRC, path).replaceAll('\\', '/');
    const allowed = ALLOWED[file] ?? {};
    return loadingTextsWithWordsIn(readFileSync(path, 'utf8'))
      .filter(({ text }) => !Object.hasOwn(allowed, text))
      .map(({ line, text }) => `${file}:${String(line)} ${text}`);
  });
  expect(found, 'keep what is on screen; Button `waiting`, a skeleton or nothing').toEqual([]);
});

test('every allowed text is still there: a fixed one leaves the list', () => {
  const stale = Object.entries(ALLOWED).flatMap(([file, texts]) => {
    const there = new Set(
      loadingTextsWithWordsIn(readFileSync(join(SRC, file), 'utf8')).map(({ text }) => text),
    );
    return Object.keys(texts)
      .filter((text) => !there.has(text))
      .map((text) => `${file}: ${text}`);
  });
  expect(stale, 'remove the entry of a text that is gone').toEqual([]);
});
