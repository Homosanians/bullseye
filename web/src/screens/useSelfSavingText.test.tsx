import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { useSelfSavingText } from './useSelfSavingText';

/** A field over the hook, and a server whose answers come one by one. */
function show(refused: 'back' | 'keep' = 'back') {
  const sent: string[] = [];
  const waiting: { resolve: (text: string) => void; reject: (error: unknown) => void }[] = [];
  function Field() {
    const text = useSelfSavingText({
      stored: 'A',
      clean: (typed) => typed.trim(),
      refused,
      save: (next) =>
        new Promise((resolve, reject) => {
          sent.push(next);
          waiting.push({ resolve, reject });
        }),
    });
    return (
      <>
        <input
          aria-label="Name"
          aria-invalid={text.failure !== null}
          value={text.text}
          onChange={(event) => {
            text.type(event.target.value);
          }}
          onBlur={text.commit}
          onKeyDown={(event) => {
            if (event.key === 'Enter') text.commit();
            if (event.key === 'Escape') text.revert();
          }}
        />
        <button>Elsewhere</button>
      </>
    );
  }
  render(<Field />);
  const user = userEvent.setup();
  const field = screen.getByLabelText('Name');
  const end = async (how: (one: (typeof waiting)[number]) => void) => {
    await waitFor(() => {
      expect(waiting).not.toHaveLength(0);
    });
    await act(async () => {
      how(waiting.shift() as (typeof waiting)[number]);
      await Promise.resolve();
    });
  };
  return {
    sent,
    field,
    user,
    write: async (text: string) => {
      await user.clear(field);
      await user.type(field, text);
    },
    leave: () => user.click(screen.getByRole('button', { name: 'Elsewhere' })),
    answer: (text: string) =>
      end((one) => {
        one.resolve(text);
      }),
    refuse: () =>
      end((one) => {
        one.reject(new Error('No'));
      }),
  };
}

test('a text left is saved, and the field shows what the server stored', async () => {
  const { sent, field, write, leave, answer } = show();
  await write(' b ');
  await leave();
  expect(sent).toEqual(['b']);
  await answer('B');
  expect(field).toHaveValue('B');
});

test('Enter and then leaving the field saves once', async () => {
  const { sent, user, write, leave, answer } = show();
  await write('B');
  await user.keyboard('{Enter}');
  await leave();
  await answer('B');
  expect(sent).toEqual(['B']);
});

test('a text left as it was saves nothing', async () => {
  const { sent, field, write, leave } = show();
  await write(' A');
  await leave();
  expect(sent).toEqual([]);
  expect(field).toHaveValue('A');
});

test('a text typed and left during a save goes after it, one save at a time', async () => {
  const { sent, field, write, leave, answer } = show();
  await write('B');
  await leave();
  await write('C');
  await leave();
  expect(sent).toEqual(['B']);
  await answer('B');
  expect(field).toHaveValue('C');
  await waitFor(() => {
    expect(sent).toEqual(['B', 'C']);
  });
  await answer('C');
  expect(field).toHaveValue('C');
});

test('the stored text put back during a save is sent too', async () => {
  const { sent, field, write, leave, answer } = show();
  await write('B');
  await leave();
  await write('A');
  await leave();
  await answer('B');
  await answer('A');
  expect(sent).toEqual(['B', 'A']);
  expect(field).toHaveValue('A');
});

test('what is being typed when an answer comes stays, and goes as the field is left', async () => {
  const { sent, field, user, write, leave, answer } = show();
  await write('B');
  await user.keyboard('{Enter}');
  await user.type(field, 'c');
  await answer('B');
  expect(field).toHaveValue('Bc');
  await leave();
  expect(sent).toEqual(['B', 'Bc']);
});

test('a refused text goes back to what is stored and is marked, and can be sent again', async () => {
  const { sent, field, write, leave, refuse } = show();
  await write('B');
  await leave();
  await refuse();
  expect(field).toHaveValue('A');
  expect(field).toBeInvalid();
  await write('B');
  expect(field).toBeValid();
  await leave();
  expect(sent).toEqual(['B', 'B']);
});

test('a refusal says nothing about what was typed since', async () => {
  const { field, user, write, refuse } = show();
  await write('B');
  await user.keyboard('{Enter}');
  await user.type(field, 'c');
  await refuse();
  expect(field).toHaveValue('Bc');
  expect(field).toBeValid();
});

test('a text whose refusal keeps the typing stays, marked, and Escape puts the stored one back', async () => {
  const { field, user, write, leave, refuse } = show('keep');
  await write('B');
  await leave();
  await refuse();
  expect(field).toHaveValue('B');
  expect(field).toBeInvalid();
  await user.click(field);
  await user.keyboard('{Escape}');
  expect(field).toHaveValue('A');
  expect(field).toBeValid();
});
