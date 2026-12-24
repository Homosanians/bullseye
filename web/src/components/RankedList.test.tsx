import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { RankedList } from './RankedList';

const CHOICES = [
  { value: 'H265', label: 'H.265' },
  { value: 'H264', label: 'H.264' },
  { value: 'MJPEG', label: 'MJPEG' },
];

function Harness({ start, onChange }: { start: string[]; onChange?: (values: string[]) => void }) {
  const [values, setValues] = useState(start);
  return (
    <RankedList
      label="Video codecs"
      choices={CHOICES}
      values={values}
      empty="Leaves the camera as it is"
      add="Add a codec"
      onChange={(next) => {
        setValues(next);
        onChange?.(next);
      }}
    />
  );
}

const names = () => screen.getAllByRole('listitem').map((item) => item.textContent);

test('an empty list says what empty means and offers every choice to add', async () => {
  const user = userEvent.setup();
  render(<Harness start={[]} />);

  expect(screen.getByRole('group', { name: 'Video codecs' })).toHaveTextContent(
    'Leaves the camera as it is',
  );
  expect(screen.queryAllByRole('listitem')).toHaveLength(0);
  await user.click(screen.getByRole('combobox', { name: 'Add to Video codecs' }));
  expect(
    screen
      .getAllByRole('option')
      .filter((option) => option.getAttribute('aria-disabled') !== 'true')
      .map((option) => option.textContent),
  ).toEqual(['H.265', 'H.264', 'MJPEG']);
});

test('adding puts the codec last and takes it off the add list', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={['H264']} onChange={onChange} />);

  await user.click(screen.getByRole('combobox', { name: 'Add to Video codecs' }));
  await user.click(screen.getByRole('option', { name: 'H.265' }));

  expect(onChange).toHaveBeenLastCalledWith(['H264', 'H265']);
  expect(names()).toEqual(['1H.264', '2H.265']);
  await user.click(screen.getByRole('combobox', { name: 'Add to Video codecs' }));
  expect(screen.queryByRole('option', { name: 'H.265' })).toBeNull();
});

test('the arrows on a lifted handle reorder, and Space saves the order once', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={['H264', 'H265', 'MJPEG']} onChange={onChange} />);

  screen.getByRole('button', { name: 'Move MJPEG' }).focus();
  await user.keyboard(' {ArrowUp}{ArrowUp}');
  // The places are renumbered as it moves; nothing is kept until it is dropped.
  expect(names()).toEqual(['1MJPEG', '2H.264', '3H.265']);
  expect(onChange).not.toHaveBeenCalled();
  await user.keyboard(' ');
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange).toHaveBeenLastCalledWith(['MJPEG', 'H264', 'H265']);
});

test('a drag of the handle reorders', () => {
  const onChange = vi.fn();
  render(<Harness start={['H264', 'H265', 'MJPEG']} onChange={onChange} />);
  for (const [at, row] of screen.getAllByRole('listitem').entries()) {
    row.getBoundingClientRect = () => ({ top: at * 40, height: 40 }) as DOMRect;
  }
  const handle = screen.getByRole('button', { name: 'Move H.264' });
  screen.getByRole('list').setPointerCapture = () => undefined;
  fireEvent.pointerDown(handle, { button: 0, pointerId: 1, pointerType: 'touch', clientY: 20 });
  fireEvent.pointerMove(handle, { pointerId: 1, clientY: 119 });
  fireEvent.pointerUp(handle, { pointerId: 1 });
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange).toHaveBeenLastCalledWith(['H265', 'MJPEG', 'H264']);
});

test('one codec alone has nowhere to go, and a list switched off takes no change', () => {
  const { rerender } = render(<Harness start={['H264']} />);
  expect(screen.getByRole('button', { name: 'Move H.264' })).toBeDisabled();
  rerender(
    <RankedList
      label="Off"
      choices={CHOICES}
      values={['H264', 'H265']}
      empty=""
      disabled
      onChange={() => undefined}
    />,
  );
  expect(screen.getByRole('button', { name: 'Move H.265' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Remove H.265' })).toBeDisabled();
  expect(screen.getByRole('combobox')).toBeDisabled();
});

test('the add row says what it adds, under the listed ones in the same frame', () => {
  render(<Harness start={['H264']} />);
  const add = screen.getByRole('combobox', { name: 'Add to Video codecs' });
  expect(add).toHaveTextContent('Add a codec');
  expect(add.closest('[data-ranked-frame]')).toContainElement(screen.getByRole('listitem'));
});

test('remove takes the codec out, and a full list has no add field', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={['H264', 'H265', 'MJPEG']} onChange={onChange} />);

  expect(screen.queryByRole('combobox')).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Remove H.265' }));

  expect(onChange).toHaveBeenLastCalledWith(['H264', 'MJPEG']);
  expect(screen.getByRole('combobox', { name: 'Add to Video codecs' })).toBeInTheDocument();
});

test('a refused list has a control marked refused, so a refused save can focus it', () => {
  const props = { label: 'Video codecs', choices: CHOICES, empty: '', onChange: () => undefined };
  const { rerender } = render(<RankedList {...props} values={['H264']} invalid />);
  expect(screen.getByRole('combobox')).toHaveAttribute('aria-invalid', 'true');
  // With every value listed there is no add row: the first remove stands in.
  rerender(<RankedList {...props} values={['H264', 'H265', 'MJPEG']} invalid />);
  expect(screen.getByRole('button', { name: 'Remove H.264' })).toHaveAttribute(
    'aria-invalid',
    'true',
  );
  rerender(<RankedList {...props} values={['H264']} />);
  expect(screen.getByRole('combobox')).not.toHaveAttribute('aria-invalid');
});
