/** What a person types or chooses in, by the component's name. A search narrows a list and sends nothing. */
const FIELD =
  /^(input|textarea|select|Select|Switch|SegmentedControl|CheckboxTree|Slider|.*(Input|Field|Fields|Checkbox|Choice|Radio|RadioGroup|Pick|Picker))$/;
const NO_FIELD = /^(SearchField|SavingFields)$/;

/** The ways a form that stays on screen keeps what was changed while its save was on its way. */
const KEEPS = new Set(['changedSince', 'useSelfSavingText', 'useAutoSave', 'useEditCount']);

const nameOf = (element) => (element.name.type === 'JSXIdentifier' ? element.name.name : '');
const attribute = (element, name) =>
  element.attributes.find((one) => one.type === 'JSXAttribute' && one.name.name === name);

/** A button that shows that it waits for an answer, or is off until there is one. */
const waits = (button) =>
  attribute(button, 'busy') !== undefined ||
  attribute(button, 'waiting') !== undefined ||
  /\b(busy|pending|saving)\b/.test(
    JSON.stringify(attribute(button, 'disabled')?.value ?? null, (key, value) =>
      key === 'parent' || key === 'tokens' ? undefined : value,
    ),
  );

/**
 * A button that waits for an answer and a field, in one function: what is typed in the field
 * meanwhile is lost if the form closes on the answer. So the field stands in `SavingFields`, or the
 * function keeps what was changed since (`changedSince`, a text that saves itself). One report a
 * function, at its first such button: a form whose fields are not part of what is sent, or that
 * keeps them in another file, says so there with the reason.
 *
 * Not seen: a field whose button stands in another function, and a form with no such button.
 */
export const savingFieldsRule = {
  meta: {
    type: 'problem',
    schema: [],
    messages: {
      loses:
        'What is typed in a field of this form while the answer is on its way may be lost with it. Put the fields of a form that closes in SavingFields; a form that stays keeps them with changedSince.',
    },
  },
  create(context) {
    /** What each top-level function draws. */
    const drawn = new Map();
    const owner = (node) => {
      const ancestors = context.sourceCode.getAncestors(node);
      return ancestors.find((one) => /Function/.test(one.type)) ?? null;
    };
    const of = (node) => {
      const by = owner(node);
      const known = drawn.get(by) ?? { button: null, keeps: false, loses: false };
      drawn.set(by, known);
      return known;
    };
    return {
      JSXOpeningElement(node) {
        const name = nameOf(node);
        if (name === 'Button' && waits(node)) of(node).button ??= node;
        if (!FIELD.test(name) || NO_FIELD.test(name)) return;
        // Shown, not typed in; and a file is chosen by a button.
        const type = attribute(node, 'type')?.value?.value;
        if (attribute(node, 'readOnly')?.value === null || type === 'file' || type === 'hidden')
          return;
        const held = context.sourceCode
          .getAncestors(node)
          .some(
            (one) => one.type === 'JSXElement' && nameOf(one.openingElement) === 'SavingFields',
          );
        if (!held) of(node).loses = true;
      },
      CallExpression(node) {
        if (node.callee.type === 'Identifier' && KEEPS.has(node.callee.name)) of(node).keeps = true;
      },
      'Program:exit'() {
        for (const { button, keeps, loses } of drawn.values()) {
          if (button !== null && loses && !keeps)
            context.report({ node: button, messageId: 'loses' });
        }
      },
    };
  },
};
