import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * A setting field's children are rows it reveals (a note there sat at an odd
 * indent). They are drawn after the row, at the card's edge, so a `<SettingNote>` there sits away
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

/**
 * `<SettingNote>`s handed to a `…Setting` field as children: straight, in a fragment, behind
 * `{cond && …}` or `{a ? b : c}`, or returned by a callback (`{list.map((x) => <SettingNote …/>)}`).
 */
function notesInFields(file: string, text = readFileSync(file, 'utf8')): string[] {
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const found: string[] = [];
  const returned = (body: ts.ConciseBody): ts.Node[] => {
    if (!ts.isBlock(body)) return childNotes(body);
    const values: ts.Node[] = [];
    const walk = (node: ts.Node) => {
      if (ts.isFunctionLike(node)) return; // a nested function's returns are its own
      if (ts.isReturnStatement(node) && node.expression) values.push(node.expression);
      ts.forEachChild(node, walk);
    };
    ts.forEachChild(body, walk);
    return values.flatMap(childNotes);
  };
  function childNotes(node: ts.Node): ts.Node[] {
    if (ts.isJsxElement(node)) return tagName(node) === 'SettingNote' ? [node] : [];
    if (ts.isJsxSelfClosingElement(node))
      return node.tagName.getText() === 'SettingNote' ? [node] : [];
    if (ts.isJsxFragment(node)) return node.children.flatMap(childNotes);
    if (ts.isJsxExpression(node)) return node.expression ? childNotes(node.expression) : [];
    if (ts.isParenthesizedExpression(node)) return childNotes(node.expression);
    if (ts.isBinaryExpression(node)) return childNotes(node.right);
    if (ts.isConditionalExpression(node))
      return [...childNotes(node.whenTrue), ...childNotes(node.whenFalse)];
    if (ts.isArrayLiteralExpression(node)) return node.elements.flatMap(childNotes);
    if (ts.isCallExpression(node)) return node.arguments.flatMap(childNotes);
    if (ts.isArrowFunction(node) || ts.isFunctionExpression(node)) return returned(node.body);
    return [];
  }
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

test('the guard catches the shapes it was written for, the old Model card among them', () => {
  const fixture = `
    const a = (
      <ChoiceSetting look="radios">
        {refused.map((model) => (
          <SettingNote key={model.name}>
            {model.name} is refused: {model.refused}
          </SettingNote>
        ))}
      </ChoiceSetting>
    );
    const b = (
      <NumberSetting>
        {shown && <SettingNote>one</SettingNote>}
        {wide ? <SettingNote>two</SettingNote> : null}
        {lines.map(function (line) {
          return <SettingNote>{line}</SettingNote>;
        })}
      </NumberSetting>
    );
    const fine = (
      <ChoiceSetting note="Today is shown as 11/08/2026.">
        {mode === 'ntp' && <NtpServerSetting scope={scope} />}
      </ChoiceSetting>
    );
  `;
  expect(notesInFields(resolve(SRC, 'fixture.tsx'), fixture)).toEqual([
    'fixture.tsx:5 in <ChoiceSetting>',
    'fixture.tsx:13 in <NumberSetting>',
    'fixture.tsx:14 in <NumberSetting>',
    'fixture.tsx:16 in <NumberSetting>',
  ]);
});

test('no SettingNote is handed to a setting field as a child: it is the field’s note or (i)', () => {
  expect(sources(SRC).flatMap((file) => notesInFields(file))).toEqual([]);
});
