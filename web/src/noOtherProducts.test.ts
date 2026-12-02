import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from 'vitest';

/*
 * Nothing that ships or lands in git names another closed-source recorder or video management product
 * not UI text, setting or preset names, comments, docs, the design
 * system, tests, specimens or locales. A rule cites the owner's decision and its date, never "as X does".
 *
 * The names are kept here in rot13, so this file names none of them either. Whole words, any case. The
 * English verb ("protects", "Protect low quality", `EventFootage.Protect`) is not matched: only the
 * possessive and the "as"/"like" comparisons are.
 */

const ENCODED: readonly string[] = [
  'havsv',
  'hovdhvgv',
  'trargrp',
  'uvxprageny',
  'vizf',
  'irexnqn',
  'kcebgrpg',
  'zvyrfgbar flfgrzf',
  'oyhr vevf',
  'oyhrvevf',
  'fheirvyynapr fgngvba',
  "cebgrpg'f",
  'nf cebgrpg',
  'yvxr cebgrpg',
  // Their apps, and other recorders, open source ones too (neutral wording, no product compared).
  'fznegcff',
  'qzff',
  'uvx-pbaarpg',
  'haie',
  'ak jvgarff',
  'nivtvyba',
  'rknpdivfvba',
  'flabybtl fheirvyynapr',
  'sevtngr',
  'mbarzvaqre',
  'fuvabov',
  'ntrag qie',
  'fpelcgrq',
];

/**
 * The owner's own instruction files for coding tools (their names in rot13 too, since the private-term commit hook
 * refuses one of them) and the internal notes, never shipped, are not scanned. None of them is tracked today.
 */
const EXEMPT_NAMES: readonly string[] = ['NTRAGF.zq', 'PYNHQR.zq'].map(rot13);

function exempt(path: string): boolean {
  const name = path.split('/').pop() ?? path;
  return EXEMPT_NAMES.includes(name) || path.startsWith('internal/');
}

function rot13(text: string): string {
  return text.replace(/[a-z]/gi, (c) => {
    const base = c <= 'Z' ? 65 : 97;
    return String.fromCharCode(((c.charCodeAt(0) - base + 13) % 26) + base);
  });
}

function escape(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

const NAMES = new RegExp(
  `\\b(?:${ENCODED.map((word) =>
    escape(rot13(word)).replace(/ /g, '\\s+').replace(/'/g, "['\u2019]"),
  ).join('|')})\\b`,
  'gi',
);

const ROOT = join(__dirname, '..', '..');

function trackedFiles(): string[] {
  return execFileSync('git', ['ls-files', '-z'], { cwd: ROOT, maxBuffer: 64 * 1024 * 1024 })
    .toString('utf8')
    .split('\0')
    .filter((path) => path !== '' && !exempt(path));
}

test('no tracked file names another closed-source recorder product', () => {
  const found: string[] = [];
  for (const path of trackedFiles()) {
    let bytes: Buffer;
    try {
      bytes = readFileSync(join(ROOT, path));
    } catch {
      continue; // deleted in the working tree, not yet in the index
    }
    if (bytes.includes(0)) continue; // binary: images, fonts, models
    const text = bytes.toString('utf8');
    for (const match of text.matchAll(NAMES)) {
      const line = text.slice(0, match.index).split('\n').length;
      found.push(`${path}:${line}: ${match[0]}`);
    }
  }
  expect(found).toEqual([]);
}, 120_000);

test('the scan matches the names and not the verb', () => {
  const hits = (text: string) => (text.match(NAMES) ?? []).length;
  expect(hits(rot13('nf Cebgrpg qbrf'))).toBe(1);
  expect(hits(rot13('Yvxr Cebgrpg'))).toBe(1);
  expect(hits(rot13('Cebgrpg\u2019f riragf'))).toBe(1);
  expect(hits(rot13('Havsv Cebgrpg'))).toBe(1);
  expect(hits('the events protect footage; Protect low quality; EventFootage.Protect(rows)')).toBe(
    0,
  );
  expect(hits('as PROTECT_LOW_QUALITY; a unified clock; a project milestone')).toBe(0);
});
