import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Suspense, useState } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { page } from '../staleBuild';
import { lazyPart } from './lazyPart';

/*
 * A part of a screen whose code does not come fails alone: what is typed beside it stays, the part can
 * be tried again, and the page is never reloaded unless the person says so.
 */

let reload: ReturnType<typeof vi.fn<() => void>>;

beforeEach(() => {
  reload = vi.fn<() => void>();
  vi.spyOn(page, 'reload').mockImplementation(reload);
  vi.spyOn(page, 'readEntry').mockRejectedValue(new TypeError('Failed to fetch'));
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.restoreAllMocks();
});

const GONE = () =>
  Promise.reject(
    new TypeError('Failed to fetch dynamically imported module: https://bullseye.local/Part.js'),
  );

/** A screen with a field and a part whose code comes as `answers` say, one for each time it is asked. */
function renderPart(answers: (() => Promise<{ default: (props: { says: string }) => string }>)[]) {
  const load = vi.fn(() => (answers.shift() ?? GONE)());
  const Part = lazyPart(load);
  function Screen() {
    const [open, setOpen] = useState(true);
    return (
      <>
        <input aria-label="Typed" />
        <button
          type="button"
          onClick={() => {
            setOpen((was) => !was);
          }}
        >
          Open or close
        </button>
        {open && (
          <Suspense fallback={null}>
            <Part says="here" />
          </Suspense>
        )}
      </>
    );
  }
  render(<Screen />);
  return load;
}
const COMES = () =>
  Promise.resolve({ default: ({ says }: { says: string }) => `The part is ${says}` });

test('a part whose code does not come says so in its place, and comes when it is tried again', async () => {
  const load = renderPart([GONE, GONE, COMES]);
  const user = userEvent.setup();
  await user.type(screen.getByRole('textbox', { name: 'Typed' }), 'kept');
  expect(await screen.findByRole('alert')).toHaveTextContent('This part could not be loaded.');
  // Once is a slow moment: nothing to reload the page for.
  expect(screen.queryByRole('button', { name: 'Reload' })).toBeNull();

  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('This part could not be loaded.');
  await user.click(screen.getByRole('button', { name: 'Try again' }));

  expect(await screen.findByText('The part is here')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(screen.getByRole('textbox', { name: 'Typed' })).toHaveValue('kept');
  expect(load).toHaveBeenCalledTimes(3);
  expect(reload).not.toHaveBeenCalled();
});

test('a part that fails a second time offers Reload beside Try again', async () => {
  renderPart([GONE, GONE, COMES]);
  const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Try again' }));

  // A browser may keep the failed code for as long as the page is open.
  const again = await screen.findByRole('button', { name: 'Try again' });
  await user.click(screen.getByRole('button', { name: 'Reload' }));
  expect(reload).toHaveBeenCalledTimes(1);
  await user.click(again);
  expect(await screen.findByText('The part is here')).toBeInTheDocument();
});

test('a part opened again after it failed is asked for again by itself', async () => {
  renderPart([GONE, COMES]);
  const user = userEvent.setup();
  expect(await screen.findByRole('alert')).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Open or close' }));
  await user.click(screen.getByRole('button', { name: 'Open or close' }));

  expect(await screen.findByText('The part is here')).toBeInTheDocument();
});

test('with a newer build on the server the part offers Reload, and the page waits for the person', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue('./assets/index-new.js');
  renderPart([GONE]);

  const button = await screen.findByRole('button', { name: 'Reload' });
  expect(screen.getByRole('alert')).toHaveTextContent('Changes that are not saved are lost.');
  // Nothing failed: it is a notice, in no error's red.
  expect(screen.getByRole('alert').querySelector('[data-tone="info"]')).not.toBeNull();
  expect(reload).not.toHaveBeenCalled();
  await userEvent.click(button);
  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
});
