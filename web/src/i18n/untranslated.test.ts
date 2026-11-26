import { readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * UI text goes through catalog keys (design-system/writing.md). Moving today's screens
 * is phase 1, so this is a ratchet, as ModuleIsolationTests is: untranslated-baseline.json records,
 * per file, how many English literals the screen still draws, and a file may only go down. A new
 * file with a literal fails, a count that rises fails, and a count that falls fails until the
 * baseline is lowered with it, so the record stays true:
 *
 *   I18N_RATCHET_WRITE=1 npx vitest run src/i18n/untranslated.test.ts
 *
 * rewrites the baseline, and only when no file went up. What counts: JSX text with a letter, and a
 * string with a letter given as a text prop (label, title, aria-label, placeholder, ...) or as a
 * child in braces (`{busy ? 'Saving' : 'Save'}`). Tests and the development-only pages (the design
 * system page, the component gallery) are not counted.
 */

const ROOT = join(__dirname, '..');
const BASELINE = join(__dirname, 'untranslated-baseline.json');

/** Lower this as screens move to the catalogs; raising it is the owner's decision. */
const KNOWN_AT_MOST = 1884;

/** Props whose string is words the user reads. */
const TEXT_PROP =
  /^(label|title|placeholder|alt|aria-label|aria-description|aria-valuetext|info|about|why|rule|detail|note|empty|error|hint|unit|description|caption|heading|word|words|summary)$|(Label|Note|Heading|Title|Text)$/;

const LETTER = /\p{L}/u;

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? sources(full) : [full];
  });
}

function pathOf(file: string): string {
  return relative(ROOT, file).split(sep).join('/');
}

function counted(path: string): boolean {
  if (!path.endsWith('.tsx') || /\.test\.tsx$/.test(path)) return false;
  return !(
    path.startsWith('test/') ||
    path.startsWith('designSystem/') ||
    // A module's specimens for the design-system page (1f Task 17): its development-only words.
    /^modules\/[^/]+\/specimens\.tsx$/.test(path) ||
    path === 'screens/Gallery.tsx'
  );
}

/** The strings with a letter that an expression can evaluate to, through ?:, &&, || and ??. */
function wordsIn(node: ts.Expression): number {
  if (ts.isParenthesizedExpression(node)) return wordsIn(node.expression);
  if (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) {
    return LETTER.test(node.text) ? 1 : 0;
  }
  if (ts.isTemplateExpression(node)) {
    const parts = [node.head.text, ...node.templateSpans.map((span) => span.literal.text)];
    return parts.some((part) => LETTER.test(part)) ? 1 : 0;
  }
  if (ts.isConditionalExpression(node)) return wordsIn(node.whenTrue) + wordsIn(node.whenFalse);
  if (
    ts.isBinaryExpression(node) &&
    [
      ts.SyntaxKind.AmpersandAmpersandToken,
      ts.SyntaxKind.BarBarToken,
      ts.SyntaxKind.QuestionQuestionToken,
    ].includes(node.operatorToken.kind)
  ) {
    return wordsIn(node.left) + wordsIn(node.right);
  }
  return 0;
}

/** How many English literals one file draws. */
export function untranslatedIn(text: string, fileName = 'file.tsx'): number {
  const source = ts.createSourceFile(
    fileName,
    text,
    ts.ScriptTarget.Latest,
    true,
    ts.ScriptKind.TSX,
  );
  let count = 0;
  const visit = (node: ts.Node) => {
    if (ts.isJsxText(node) && LETTER.test(node.text)) count += 1;
    else if (ts.isJsxAttribute(node) && TEXT_PROP.test(node.name.getText(source))) {
      const value = node.initializer;
      if (value && ts.isStringLiteral(value)) count += LETTER.test(value.text) ? 1 : 0;
      else if (value && ts.isJsxExpression(value) && value.expression) {
        count += wordsIn(value.expression);
      }
      return;
    } else if (
      ts.isJsxExpression(node) &&
      node.expression &&
      (ts.isJsxElement(node.parent) || ts.isJsxFragment(node.parent))
    ) {
      count += wordsIn(node.expression);
    }
    ts.forEachChild(node, visit);
  };
  visit(source);
  return count;
}

function current(): Record<string, number> {
  const counts: Record<string, number> = {};
  for (const file of sources(ROOT)) {
    const path = pathOf(file);
    if (!counted(path)) continue;
    const count = untranslatedIn(readFileSync(file, 'utf8'), path);
    if (count > 0) counts[path] = count;
  }
  return Object.fromEntries(Object.entries(counts).sort(([a], [b]) => a.localeCompare(b)));
}

test('no screen draws more English literals than the baseline records, and the baseline is current', () => {
  const baseline = JSON.parse(readFileSync(BASELINE, 'utf8')) as Record<string, number>;
  const now = current();
  const rose = Object.entries(now)
    .filter(([path, count]) => count > (baseline[path] ?? 0))
    .map(
      ([path, count]) =>
        `${path}: ${count} literals, the baseline allows ${baseline[path] ?? 0}. Use t() with a catalog key (design-system/writing.md).`,
    );
  expect(rose).toEqual([]);
  if (process.env.I18N_RATCHET_WRITE === '1') {
    writeFileSync(BASELINE, `${JSON.stringify(now, null, 2)}\n`);
    return;
  }
  const fell = Object.entries(baseline)
    .filter(([path, count]) => (now[path] ?? 0) < count)
    .map(
      ([path, count]) =>
        `${path}: ${now[path] ?? 0} literals now, the baseline says ${count}. Lower it: I18N_RATCHET_WRITE=1 npx vitest run src/i18n/untranslated.test.ts`,
    );
  expect(fell).toEqual([]);
});

test('the baseline only shrinks', () => {
  const baseline = JSON.parse(readFileSync(BASELINE, 'utf8')) as Record<string, number>;
  const total = Object.values(baseline).reduce((sum, count) => sum + count, 0);
  expect(total).toBeLessThanOrEqual(KNOWN_AT_MOST);
});

test('the scan counts JSX text, text props and strings in braces, and nothing else', () => {
  expect(
    untranslatedIn(`
      const a = <p className="row" id="x">Hello</p>;
      const b = <Button label="Save" aria-label={busy ? 'Saving' : 'Save'} variant="primary" />;
      const c = <h1>{first ? 'Create' : t('signIn.title')}</h1>;
      const d = <TextInput label={t('signIn.username')} name="username" />;
      const e = <span>{count} {' '}</span>;
    `),
  ).toBe(5);
});
