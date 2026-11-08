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

test('the cameras are one CheckboxTree under "All cameras"; a ticked camera carries its choice at the row end', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Places start={{ whole: ['gate'], zoned: {} }} onChange={onChange} />);

  const tree = screen.getByRole('group', { name: 'Cameras' });
  const all = within(tree).getByRole('checkbox', { name: 'All cameras' });
  expect((all as HTMLInputElement).indeterminate).toBe(true);
  // No wide strip under the camera: a small choice at the end of its row.
  expect(screen.queryByRole('radiogroup')).toBeNull();
  const choice = screen.getByRole('button', { name: 'Gate: Whole picture' });
  expect(choice).toHaveAttribute('aria-expanded', 'false');
  // An unticked camera has none.
  expect(screen.queryByRole('button', { name: /^Yard:/ })).toBeNull();

  await user.click(within(tree).getByRole('checkbox', { name: 'Yard' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['gate', 'yard'], zoned: {} });
  await user.click(all);
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['gate', 'yard', 'barn'], zoned: {} });
  await user.click(all);
  expect(onChange).toHaveBeenLastCalledWith({ whole: [], zoned: {} });
});

test('the choice opens the zone choice under its row: whole picture or some zones, "2 zones" after', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Places start={{ whole: ['gate', 'yard'], zoned: {} }} onChange={onChange} />);

  await user.click(screen.getByRole('button', { name: 'Gate: Whole picture' }));
  const where = screen.getByRole('radiogroup', { name: 'Gate: where' });
  await user.click(within(where).getByRole('radio', { name: 'In zones' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['yard'], zoned: { gate: [] } });
  // None picked yet: said plainly, the camera counts nowhere until one is.
  expect(screen.getByText('Pick a zone, or this camera counts nowhere.')).toBeInTheDocument();

  const zones = screen.getByRole('group', { name: 'Gate: zones, any of' });
  await user.click(within(zones).getByRole('checkbox', { name: 'Dune' }));
  await user.click(within(zones).getByRole('checkbox', { name: 'Path' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['yard'], zoned: { gate: ['z1', 'z2'] } });
  expect(screen.getByRole('button', { name: 'Gate: 2 zones' })).toHaveAttribute(
    'aria-expanded',
    'true',
  );

  await user.click(within(where).getByRole('radio', { name: 'Whole picture' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['yard', 'gate'], zoned: {} });
  await user.click(screen.getByRole('button', { name: 'Gate: Whole picture' }));
  expect(screen.queryByRole('radiogroup')).toBeNull();
});

test('a camera without zones reads "Whole picture"; an administrator also gets "Draw zones"', () => {
  const { unmount } = render(<Places start={{ whole: ['yard'], zoned: {} }} />);
  expect(screen.getByText('Whole picture')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Yard:/ })).toBeNull();
  unmount();
  render(<Places start={{ whole: ['yard'], zoned: {} }} admin />);
  expect(screen.getByText('Whole picture')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Draw zones on Yard' })).toHaveAttribute(
    'href',
    '#/devices/yard',
  );
});

test('a camera not in my list is kept as it was, and clearing one keeps the others zones', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <Places
      start={{ whole: ['hidden-cam', 'yard'], zoned: { gate: ['z1'] } }}
      onChange={onChange}
    />,
  );
  await user.click(screen.getByRole('checkbox', { name: 'Yard' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['hidden-cam'], zoned: { gate: ['z1'] } });
  await user.click(screen.getByRole('checkbox', { name: 'Barn' }));
  expect(onChange).toHaveBeenLastCalledWith({
    whole: ['hidden-cam', 'barn'],
    zoned: { gate: ['z1'] },
  });
});

test('the search narrows the list, keeps the picked cameras shown, and "All matching cameras" acts on the matches', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Places start={{ whole: ['gate'], zoned: {} }} onChange={onChange} />);
  await user.type(screen.getByRole('searchbox', { name: 'Search cameras' }), 'ar');
  const tree = screen.getByRole('group', { name: 'Cameras' });
  expect(within(tree).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(within(tree).getByRole('checkbox', { name: 'Barn' })).toBeInTheDocument();
  expect(within(tree).getByRole('checkbox', { name: 'Yard' })).toBeInTheDocument();
  await user.click(within(tree).getByRole('checkbox', { name: 'All matching cameras' }));
  expect(onChange).toHaveBeenLastCalledWith({ whole: ['gate', 'yard', 'barn'], zoned: {} });
});
