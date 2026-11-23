import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test } from 'vitest';
import { SegmentedControl } from './SegmentedControl';
import { Select } from './Select';
import { Switch } from './Switch';
import { useSaveFailures } from './saveFailure';

/*
 * README rule 23 for a control that saves on its own: a failed save puts the old value back, marks
 * the control (error ring, why on its tooltip and in its description), says it once out of sight
 * and shows no line; the next save that takes, or the end of the mark's time, clears it.
 */
function Harness({ save }: { save: () => Promise<void> }) {
  const failures = useSaveFailures();
  const [on, setOn] = useState(false);
  const [size, setSize] = useState<'s' | 'm'>('s');
  const [tone, setTone] = useState('a');
  const change = <T,>(key: string, label: string, was: T, next: T, set: (value: T) => void) => {
    set(next);
    save().then(
      () => {
        failures.succeed(key);
      },
      () => {
        set(was);
        failures.fail(key, label, 'Bullseye is busy.');
      },
    );
  };
  return (
    <div data-testid="place">
      <Switch
        label="Lights"
        checked={on}
        saveFailure={failures.of('on')}
        onChange={(next) => {
          change('on', 'Lights', on, next, setOn);
        }}
      />
      <SegmentedControl
        label="Size"
        options={[
          { value: 's', label: 'S' },
          { value: 'm', label: 'M' },
        ]}
        value={size}
        saveFailure={failures.of('size')}
        onChange={(next) => {
          change('size', 'Size', size, next, setSize);
        }}
      />
      <Select
        label="Tone"
        options={[
          { value: 'a', label: 'A' },
          { value: 'b', label: 'B' },
        ]}
        value={tone}
        saveFailure={failures.of('tone')}
        onChange={(event) => {
          change('tone', 'Tone', tone, event.target.value, setTone);
        }}
      />
      {failures.announcer}
    </div>
  );
}

const ends = (element: Element) => {
  // jsdom has no AnimationEvent, so React listens for the prefixed name there.
  fireEvent(element, new Event('webkitAnimationEnd', { bubbles: true }));
};

/** The text in sight: everything but the read-out-only regions. */
function visibleText(element: HTMLElement) {
  const copy = element.cloneNode(true) as HTMLElement;
  for (const hidden of copy.querySelectorAll('.sr-only')) hidden.remove();
  return copy.textContent;
}

type User = ReturnType<typeof userEvent.setup>;

test.each([
  {
    kind: 'switch',
    label: 'Lights',
    control: () => screen.getByRole('switch', { name: 'Lights' }),
    change: (user: User) => user.click(screen.getByRole('switch', { name: 'Lights' })),
    back: () => screen.getByRole('switch', { name: 'Lights' }).getAttribute('aria-checked'),
    old: 'false',
  },
  {
    kind: 'segmented control',
    label: 'Size',
    control: () => screen.getByRole('radiogroup', { name: 'Size' }),
    change: (user: User) => user.click(screen.getByRole('radio', { name: 'M' })),
    back: () => String(screen.getByRole<HTMLInputElement>('radio', { name: 'S' }).checked),
    old: 'true',
  },
  {
    kind: 'select',
    label: 'Tone',
    control: () => screen.getByRole('combobox', { name: 'Tone' }),
    change: async (user: User) => {
      await user.click(screen.getByRole('combobox', { name: 'Tone' }));
      await user.click(screen.getByRole('option', { name: 'B' }));
    },
    back: () => screen.getByRole('combobox', { name: 'Tone' }).textContent,
    old: 'A',
  },
])(
  'a $kind whose save failed goes back, is marked, says it once and shows no line',
  async ({ label, control, change, back, old }) => {
    const user = userEvent.setup();
    render(<Harness save={() => Promise.reject(new Error('no'))} />);
    const place = screen.getByTestId('place');
    const textBefore = visibleText(place);

    await change(user);

    await waitFor(() => {
      expect(control()).toHaveAttribute('aria-invalid', 'true');
    });
    expect(back()).toBe(old);
    expect(control()).toHaveAttribute('title', 'Bullseye is busy.');
    expect(control()).toHaveAccessibleDescription('Bullseye is busy.');
    const said = screen.getByRole('status');
    expect(said).toHaveTextContent(`${label} was not changed. Bullseye is busy.`);
    expect(said).toHaveClass('sr-only');
    expect(visibleText(place)).toBe(textBefore);

    ends(control());
    await waitFor(() => {
      expect(control()).not.toHaveAttribute('aria-invalid');
    });
    expect(control()).not.toHaveAttribute('title');
  },
);

test('the next save that takes clears the mark', async () => {
  const user = userEvent.setup();
  let fails = true;
  render(<Harness save={() => (fails ? Promise.reject(new Error('no')) : Promise.resolve())} />);
  const lights = screen.getByRole('switch', { name: 'Lights' });
  await user.click(lights);
  await waitFor(() => {
    expect(lights).toHaveAttribute('aria-invalid', 'true');
  });

  fails = false;
  await user.click(lights);
  await waitFor(() => {
    expect(lights).not.toHaveAttribute('aria-invalid');
  });
  expect(lights).toBeChecked();
  expect(screen.getByRole('status')).toHaveTextContent('');
});
