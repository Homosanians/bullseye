import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * A setting field's children are rows it reveals. They are drawn after the row, at the card's edge, so a `<SettingNote>` there sits away
 * from the control it is about. A line about the control is the field's `note`; a why is its (i) or
 * a choice's `info` (design-system `components.md`, SettingRow).
 */

const SRC = resolve(import.meta.dirname, '..');

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return name === 'node_modules' ? [] : sources(path);
    return path.endsWith('.tsx') && !path.endsWith('.test.tsx') ? [path] : [];
  });
}

const tagName = (node: ts.JsxElement) => node.openingElement.tagName.getText();

/** `<SettingNote>`s handed straight to a `…Setting` field, also inside `{cond && …}` or `{a ? b : c}`. */
function notesInFields(file: string): string[] {
  const text = readFileSync(file, 'utf8');
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const found: string[] = [];
  const childNotes = (node: ts.Node): ts.Node[] => {
    if (ts.isJsxElement(node)) return tagName(node) === 'SettingNote' ? [node] : [];
    if (ts.isJsxSelfClosingElement(node))
      return node.tagName.getText() === 'SettingNote' ? [node] : [];
    if (ts.isJsxFragment(node)) return node.children.flatMap(childNotes);
    if (ts.isJsxExpression(node)) return node.expression ? childNotes(node.expression) : [];
    if (ts.isParenthesizedExpression(node)) return childNotes(node.expression);
    if (ts.isBinaryExpression(node)) return childNotes(node.right);
    if (ts.isConditionalExpression(node))
      return [...childNotes(node.whenTrue), ...childNotes(node.whenFalse)];
    return [];
  };
  const visit = (node: ts.Node) => {
    if (ts.isJsxElement(node) && /^[A-Z]\w*Setting$/.test(tagName(node))) {
      for (const note of node.children.flatMap(childNotes)) {
        const { line } = source.getLineAndCharacterOfPosition(note.getStart());
        found.push(
          `${relative(SRC, file).replaceAll('\\', '/')}:${line + 1} in <${tagName(node)}>`,
        );
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(source);
  return found;
}

test('no SettingNote is handed to a setting field as a child: it is the field’s note or (i)', () => {
  expect(sources(SRC).flatMap(notesInFields)).toEqual([]);
});
