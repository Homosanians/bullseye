import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useEffect, useRef, useState } from 'react';
import { expect, test } from 'vitest';
import { Modal } from './Modal';
import { SavingFields } from './SavingFields';
import { TextInput } from './TextInput';

/** A form in a dialog whose Save ends when the test says so. */
function Form({
  focusOnRefusal = false,
  refuses,
}: {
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
  return (
    <Modal title="Form" onClose={() => undefined}>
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
    </Modal>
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
