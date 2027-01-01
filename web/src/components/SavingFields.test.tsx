import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import { Modal } from './Modal';
import { SavingFields } from './SavingFields';
import { TextInput } from './TextInput';

/**
 * Some browsers take the focus from a field the moment its fieldset is switched off, in the middle of
 * React's commit, others only later. The test's DOM never does.
 */
function focusGoesAtOnce(field: HTMLElement) {
  const fieldset = field.closest('fieldset');
  if (fieldset === null) throw new Error('The field stands in no fieldset.');
  const setAttribute = fieldset.setAttribute.bind(fieldset);
  vi.spyOn(fieldset, 'setAttribute').mockImplementation((name, value) => {
    // Before, not after: this DOM takes no focus from a field that is off already.
    if (name === 'disabled' && document.activeElement === field) field.blur();
    setAttribute(name, value);
  });
}

function Dialog({ children }: { children: ReactNode }) {
  return (
    <Modal title="Form" onClose={() => undefined}>
      {children}
    </Modal>
  );
}

/** The page itself, for a form that stands in no dialog. */
function Page({ children }: { children: ReactNode }) {
  return <main>{children}</main>;
}

/** A form, in a dialog unless told otherwise, whose Save ends when the test says so. */
function Form({
  inDialog = true,
  focusOnRefusal = false,
  refuses,
}: {
  inDialog?: boolean;
  focusOnRefusal?: boolean;
  /** The field the answer refuses, which is marked with the reason. */
  refuses?: 'First';
}) {
  const [busy, setBusy] = useState(false);
  const [refused, setRefused] = useState(0);
  const [name, setName] = useState('');
  const first = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (refused > 0 && focusOnRefusal) first.current?.focus();
  }, [refused, focusOnRefusal]);
  const Around = inDialog ? Dialog : Page;
  return (
    <Around>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          setBusy(true);
        }}
      >
        <SavingFields busy={busy}>
          <TextInput
            ref={first}
            label="First"
            defaultValue=""
            error={refused > 0 && refuses === 'First' ? 'Another word, please.' : undefined}
          />
          <TextInput
            label="Name"
            value={name}
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
        </SavingFields>
        <button type="submit">Save</button>
        <button type="button">Cancel</button>
      </form>
      <button
        type="button"
        onMouseDown={(event) => {
          // The answer is nobody's press: the focus stays.
          event.preventDefault();
        }}
        onClick={() => {
          setBusy(false);
          setRefused((was) => was + 1);
        }}
      >
        Refuse
      </button>
    </Around>
  );
}

test('the fields take nothing while their save is on its way, and take it again after', async () => {
  const user = userEvent.setup();
  render(<Form />);
  const name = screen.getByLabelText('Name');
  await user.type(name, 'Gate');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(name).toBeDisabled();
  await user.type(name, ' two');
  expect(name).toHaveValue('Gate');
  expect(screen.getByRole('button', { name: 'Cancel' })).toBeEnabled();
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  await user.type(name, ' two');
  expect(name).toHaveValue('Gate two');
});

test('a field that had the focus has it again once the save is refused, and the dialog meanwhile', async () => {
  const user = userEvent.setup();
  render(<Form />);
  const name = screen.getByLabelText('Name');
  await user.type(name, 'Gate{Enter}');
  expect(screen.getByRole('dialog')).toHaveFocus();
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(name).toHaveFocus();
});

test('the dialog has the focus meanwhile, never Cancel, where the browser takes it from the field at once', async () => {
  const user = userEvent.setup();
  render(<Form />);
  const name = screen.getByLabelText('Name');
  focusGoesAtOnce(name);
  await user.type(name, 'Gate{Enter}');
  expect(screen.getByRole('dialog')).toHaveFocus();
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(name).toHaveFocus();
});

test('a field on a page has the focus again after a refusal, where the browser takes it at once', async () => {
  const user = userEvent.setup();
  render(<Form inDialog={false} />);
  const name = screen.getByLabelText('Name');
  focusGoesAtOnce(name);
  await user.type(name, 'Gate{Enter}');
  expect(name).not.toHaveFocus();
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(name).toHaveFocus();
});

test('a focus moved to Cancel meanwhile stays there', async () => {
  const user = userEvent.setup();
  render(<Form />);
  await user.type(screen.getByLabelText('Name'), 'Gate{Enter}');
  screen.getByRole('button', { name: 'Cancel' }).focus();
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
});

test('the field that was refused has the focus, wherever it was at the press', async () => {
  const user = userEvent.setup();
  render(<Form refuses="First" />);
  await user.type(screen.getByLabelText('Name'), 'Gate{Enter}');
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(screen.getByLabelText('First')).toHaveFocus();
});

test('the refused field has the focus also where Save was clicked', async () => {
  const user = userEvent.setup();
  render(<Form refuses="First" />);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(screen.getByLabelText('First')).toHaveFocus();
});

test('a field marked before the press, by an older refusal, does not take the focus', async () => {
  const user = userEvent.setup();
  render(<Form refuses="First" />);
  const name = screen.getByLabelText('Name');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(screen.getByLabelText('First')).toBeInvalid();

  await user.type(name, 'Gate{Enter}');
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(name).toHaveFocus();
});

test('a form that names the refused field decides where the focus goes', async () => {
  const user = userEvent.setup();
  render(<Form focusOnRefusal />);
  await user.type(screen.getByLabelText('Name'), 'Gate{Enter}');
  await user.click(screen.getByRole('button', { name: 'Refuse' }));
  expect(screen.getByLabelText('First')).toHaveFocus();
});

test('they are no group of their own', () => {
  render(
    <SavingFields busy={false}>
      <TextInput label="Name" defaultValue="" />
    </SavingFields>,
  );
  expect(screen.queryByRole('group')).toBeNull();
});
