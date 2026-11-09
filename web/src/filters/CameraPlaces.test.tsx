import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import type { Zone } from '../api/types';
import { CameraPlaces } from './CameraPlaces';
import type { Places } from './places';

const zone = (id: string, name: string): Zone => ({
  id,
  name,
  kind: 'alert',
  points: [],
  labels: [],
  schedule: null,
  minBoxHeight: null,
  color: 'zone-1',
});

const CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'barn', name: 'Barn' },
];
const ZONES = new Map([['gate', [zone('z1', 'Dune'), zone('z2', 'Path')]]]);

function Places({
  start,
  onChange = vi.fn(),
  admin = false,
}: {
  start: Places;
  onChange?: (places: Places) => void;
  admin?: boolean;
}) {
  const [value, setValue] = useState(start);
  return (
    <CameraPlaces
      cameras={CAMERAS}
      zones={ZONES}
      value={value}
      admin={admin}
      onChange={(next) => {
        setValue(next);
        onChange(next);
      }}
    />
  );
}

test('the cameras are one CheckboxTree under "All cameras"; a ticked camera carries a quiet choice at the row end', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Places start={{ whole: ['gate'], zoned: {}, moving: false }} onChange={onChange} />);

  const tree = screen.getByRole('group', { name: 'Cameras' });
  const all = within(tree).getByRole('checkbox', { name: 'All cameras' });
  expect((all as HTMLInputElement).indeterminate).toBe(true);
  // No wide strip under the camera: a small choice at the end of its row.
  expect(screen.getByRole('combobox', { name: 'Gate: where' })).toHaveTextContent('Whole picture');
  // An unticked camera has none.
  expect(screen.queryByRole('combobox', { name: 'Yard: where' })).toBeNull();

  await user.click(within(tree).getByRole('checkbox', { name: 'Yard' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['gate', 'yard'], zoned: {}, moving: false });
  await user.click(all);
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['gate', 'yard', 'barn'],
    zoned: {},
    moving: false,
  });
  await user.click(all);
  expect(onChange).toHaveBeenLastCalledWith({ whole: [], zoned: {}, moving: false });
});

test('the choice is the whole picture, one zone, or some zones ticked under the row ("2 zones" after)', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <Places start={{ whole: ['gate', 'yard'], zoned: {}, moving: false }} onChange={onChange} />,
  );
  const where = () => screen.getByRole('combobox', { name: 'Gate: where' });

  await user.click(where());
  await user.click(screen.getByRole('option', { name: 'Dune' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['yard'],
    zoned: { gate: ['z1'] },
    moving: false,
  });
  expect(where()).toHaveTextContent('Dune');
  expect(screen.queryByRole('group', { name: 'Gate: zones, any of' })).toBeNull();

  await user.click(where());
  await user.click(screen.getByRole('option', { name: 'Some zones…' }));
  const zones = screen.getByRole('group', { name: 'Gate: zones, any of' });
  await user.click(within(zones).getByRole('checkbox', { name: 'Path' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['yard'],
    zoned: { gate: ['z1', 'z2'] },
    moving: false,
  });
  expect(where()).toHaveTextContent('2 zones');

  await user.click(where());
  await user.click(screen.getByRole('option', { name: 'Whole picture' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['yard', 'gate'], zoned: {}, moving: false });
  expect(screen.queryByRole('group', { name: 'Gate: zones, any of' })).toBeNull();
});

test('a camera without zones reads "Whole picture"; an administrator also gets "Draw zones…"', async () => {
  const user = userEvent.setup();
  const { unmount } = render(<Places start={{ whole: ['yard'], zoned: {}, moving: false }} />);
  expect(screen.getByText('Whole picture')).toBeInTheDocument();
  expect(screen.queryByRole('combobox', { name: 'Yard: where' })).toBeNull();
  unmount();
  render(<Places start={{ whole: ['yard'], zoned: {}, moving: false }} admin />);
  await user.click(screen.getByRole('combobox', { name: 'Yard: where' }));
  expect(screen.getByRole('option', { name: 'Draw zones…' })).toBeInTheDocument();
});
test('a camera not in my list is kept as it was, and clearing one keeps the others zones', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <Places
      start={{ whole: ['hidden-cam', 'yard'], zoned: { gate: ['z1'] }, moving: false }}
      onChange={onChange}
    />,
  );
  await user.click(screen.getByRole('checkbox', { name: 'Yard' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['hidden-cam'],
    zoned: { gate: ['z1'] },
    moving: false,
  });
  await user.click(screen.getByRole('checkbox', { name: 'Barn' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['hidden-cam', 'barn'],
    zoned: { gate: ['z1'] },
    moving: false,
  });
});

test('the search narrows the list, keeps the picked cameras shown, and "All matching cameras" acts on the matches', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Places start={{ whole: ['gate'], zoned: {}, moving: false }} onChange={onChange} />);
  await user.type(screen.getByRole('searchbox', { name: 'Search cameras' }), 'ar');
  const tree = screen.getByRole('group', { name: 'Cameras' });
  expect(within(tree).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(within(tree).getByRole('checkbox', { name: 'Barn' })).toBeInTheDocument();
  expect(within(tree).getByRole('checkbox', { name: 'Yard' })).toBeInTheDocument();
  await user.click(within(tree).getByRole('checkbox', { name: 'All matching cameras' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['gate', 'yard', 'barn'],
    zoned: {},
    moving: false,
  });
});
