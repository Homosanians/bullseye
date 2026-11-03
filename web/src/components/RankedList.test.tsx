import { render, screen } from '@testing-library/react';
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

test('up and down reorder, and the ends cannot move further', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={['H264', 'H265', 'MJPEG']} onChange={onChange} />);

  expect(screen.getByRole('button', { name: 'Move H.264 up' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Move MJPEG down' })).toBeDisabled();

  await user.click(screen.getByRole('button', { name: 'Move H.265 up' }));
  expect(onChange).toHaveBeenLastCalledWith(['H265', 'H264', 'MJPEG']);

  await user.click(screen.getByRole('button', { name: 'Move H.265 down' }));
  expect(onChange).toHaveBeenLastCalledWith(['H264', 'H265', 'MJPEG']);
  expect(names()).toEqual(['1H.264', '2H.265', '3MJPEG']);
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
