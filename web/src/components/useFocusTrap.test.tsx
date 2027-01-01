import { fireEvent, render, screen, waitFor } from '@testing-library/react';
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

test('a focus on its way to another control is not lost: an (i) that closes as Tab leaves it keeps the Tab', async () => {
  render(
    <Modal title="Add" onClose={() => {}}>
      <InfoTip about="Address">A port may be given</InfoTip>
      <TextInput label="Address" />
    </Modal>,
  );
  const tip = screen.getByRole('button', { name: 'More about Address' });
  const field = screen.getByRole('textbox', { name: 'Address' });
  tip.focus();
  await screen.findByRole('tooltip');

  // As a browser does it: the old control is left first, saying where the focus goes, and what
  // watches the page is told of the closed tip before the new control has the focus.
  tip.blur();
  tip.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: field }));
  const dialog = screen.getByRole('dialog');
  dialog.append(document.createElement('i'));
  await Promise.resolve();
  expect(document.body).toHaveFocus();

  field.focus();
  await new Promise((resolve) => setTimeout(resolve, 10));
  expect(field).toHaveFocus();
});

test('a focus that never reaches the control it was on its way to comes back into the dialog', async () => {
  render(
    <Modal title="Add" onClose={() => {}}>
      <TextInput label="Address" />
      <Button>Find</Button>
    </Modal>,
  );
  const find = screen.getByRole('button', { name: 'Find' });
  const field = screen.getByRole('textbox', { name: 'Address' });
  find.focus();
  find.blur();
  find.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: find }));
  screen.getByRole('dialog').append(document.createElement('i'));
  await waitFor(() => {
    expect(field).toHaveFocus();
  });
});

/**
 * Find is off while it looks. A browser takes the focus from a control that is switched off: some at
 * once, some with the next picture. The test's DOM never does, so `atOnce` lets it go by hand.
 */
function Looks({ atOnce, gone = false }: { atOnce: boolean; gone?: boolean }) {
  const [state, setState] = useState<'rest' | 'looking' | 'found'>('rest');
  return (
    <Modal title="Add" onClose={() => {}}>
      <Button>Cancel</Button>
      {!(gone && state === 'found') && (
        <Button
          disabled={state === 'looking'}
          onClick={(event) => {
            if (atOnce) event.currentTarget.blur();
            setState('looking');
          }}
        >
          Find
        </Button>
      )}
      {state === 'looking' && <p>Looking</p>}
      <div
        data-testid="answer"
        onPointerMove={() => {
          setState('found');
        }}
      />
    </Modal>
  );
}

const answer = () => {
  fireEvent.pointerMove(screen.getByTestId('answer'));
};

test.each([true, false])(
  'a control that is switched off as it is pressed leaves the focus to the dialog, never to another control, and has it again after (at once: %s)',
  async (atOnce) => {
    const user = userEvent.setup();
    render(<Looks atOnce={atOnce} />);
    const find = screen.getByRole('button', { name: 'Find' });
    find.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => {
      expect(screen.getByRole('dialog')).toHaveFocus();
    });
    answer();
    await waitFor(() => {
      expect(find).toHaveFocus();
    });
  },
);

test('a focus that went on to another control meanwhile stays there', async () => {
  const user = userEvent.setup();
  render(<Looks atOnce />);
  screen.getByRole('button', { name: 'Find' }).focus();
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('dialog')).toHaveFocus();
  });
  const cancel = screen.getByRole('button', { name: 'Cancel' });
  cancel.focus();
  answer();
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Find' })).toBeEnabled();
  });
  expect(cancel).toHaveFocus();
});

test('a control that is gone once it was off gives the focus to the first control of what came', async () => {
  const user = userEvent.setup();
  render(<Looks atOnce gone />);
  screen.getByRole('button', { name: 'Find' }).focus();
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('dialog')).toHaveFocus();
  });
  answer();
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
  });
});

/** Find, the first control, is off while it looks; the focus came to it from the dialog itself. */
function LooksFirst() {
  const [looking, setLooking] = useState(false);
  return (
    <Modal title="Add" onClose={() => {}}>
      <Button
        disabled={looking}
        onClick={(event) => {
          event.currentTarget.blur();
          setLooking(true);
        }}
      >
        Find
      </Button>
      <Button>Cancel</Button>
      <div
        data-testid="answer"
        onPointerMove={() => {
          setLooking(false);
        }}
      />
    </Modal>
  );
}

test('the control the dialog opened on is held for too, when it switches itself off', async () => {
  const user = userEvent.setup();
  render(<LooksFirst />);
  const find = screen.getByRole('button', { name: 'Find' });
  expect(find).toHaveFocus();
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('dialog')).toHaveFocus();
  });
  answer();
  await waitFor(() => {
    expect(find).toHaveFocus();
  });
});

test('Shift+Tab from the dialog that holds the focus goes to its last stop', async () => {
  const user = userEvent.setup();
  render(<LooksFirst />);
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('dialog')).toHaveFocus();
  });
  await user.tab({ shift: true });
  expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
});

/** Rewrite asks in a dialog of its own, and is off meanwhile; then it writes, off until the answer, unless it is `quick`. */
function Asks({ quick }: { quick: boolean }) {
  const [asking, setAsking] = useState(false);
  const [writing, setWriting] = useState(false);
  return (
    <Modal title="Presets" onClose={() => {}}>
      <Button>Add preset</Button>
      <Button
        disabled={writing || asking}
        onClick={(event) => {
          event.currentTarget.blur();
          setAsking(true);
        }}
      >
        Rewrite
      </Button>
      <div
        data-testid="answer"
        onPointerMove={() => {
          setWriting(false);
        }}
      />
      {asking && (
        <Modal title="Sure" onClose={() => {}}>
          <Button
            onClick={() => {
              setAsking(false);
              setWriting(!quick);
            }}
          >
            Yes
          </Button>
        </Modal>
      )}
    </Modal>
  );
}

test('a dialog holds the focus for the control that opened another one, when that control is off as it closes', async () => {
  const user = userEvent.setup();
  render(<Asks quick={false} />);
  const rewrite = screen.getByRole('button', { name: 'Rewrite' });
  await user.click(rewrite);
  const yes = screen.getByRole('button', { name: 'Yes' });
  await waitFor(() => {
    expect(yes).toHaveFocus();
  });
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('dialog', { name: 'Presets' })).toHaveFocus();
  });
  answer();
  await waitFor(() => {
    expect(rewrite).toHaveFocus();
  });
});

test('a control that came on again as the dialog it opened closed has the focus back', async () => {
  const user = userEvent.setup();
  render(<Asks quick />);
  const rewrite = screen.getByRole('button', { name: 'Rewrite' });
  await user.click(rewrite);
  const yes = screen.getByRole('button', { name: 'Yes' });
  await waitFor(() => {
    expect(yes).toHaveFocus();
  });
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(rewrite).toHaveFocus();
  });
});
