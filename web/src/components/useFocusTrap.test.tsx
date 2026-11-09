import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test } from 'vitest';
import { Button } from './Button';
import { InfoTip } from './InfoTip';
import { Modal } from './Modal';
import { TextInput } from './TextInput';

test("a dialog's focus starts in its first text field, not on an (i) or a button before it", () => {
  render(
    <Modal title="Add" onClose={() => {}}>
      <Button>Before</Button>
      <TextInput label="Name" labelAfter={<InfoTip about="Name">Letters only</InfoTip>} />
    </Modal>,
  );
  expect(screen.getByRole('textbox', { name: 'Name' })).toHaveFocus();
});

test('an element that is not drawn is never a stop: a hidden file picker is passed over', async () => {
  const user = userEvent.setup();
  render(
    <Modal title="Pick" onClose={() => {}}>
      <input type="file" hidden data-testid="picker" />
      <Button>Choose</Button>
      <Button>Done</Button>
    </Modal>,
  );
  expect(screen.getByRole('button', { name: 'Choose' })).toHaveFocus();
  await user.tab();
  expect(screen.getByRole('button', { name: 'Done' })).toHaveFocus();
  await user.tab();
  expect(screen.getByTestId('picker')).not.toHaveFocus();
});

function TwoSteps() {
  const [step, setStep] = useState(1);
  return (
    <Modal title="Steps" onClose={() => {}}>
      {step === 1 ? (
        <Button
          onClick={() => {
            setStep(2);
          }}
        >
          Next
        </Button>
      ) : (
        <TextInput label="Second" />
      )}
    </Modal>
  );
}

test("when a dialog's step replaces the focused control, the focus moves into the new step, never to the page", async () => {
  const user = userEvent.setup();
  render(<TwoSteps />);
  await user.click(screen.getByRole('button', { name: 'Next' }));
  await waitFor(() => {
    expect(screen.getByRole('textbox', { name: 'Second' })).toHaveFocus();
  });
  expect(document.activeElement).not.toBe(document.body);
});
