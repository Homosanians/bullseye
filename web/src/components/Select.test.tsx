import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { expect, test, vi } from 'vitest';
import { chooseOption } from '../test/chooseOption';
import { Select } from './Select';
import { cssClass } from '../test/cssClass';
import styles from './Select.module.css';

const OPTIONS = [
  { value: 'outdoor', label: 'Outdoor' },
  { value: 'indoor', label: 'Indoor' },
  { value: 'gantry', label: 'Gantry', disabled: true },
  { value: 'gate', label: 'Gate' },
  { value: 'yard', label: 'Yard' },
];

/** The rules axe can judge in jsdom (it has no layout, so colour contrast is left to the e2e). */
async function violations(root: HTMLElement) {
  const result = await axe.run(root, { rules: { 'color-contrast': { enabled: false } } });
  return result.violations.map((violation) => violation.id);
}

const combobox = () => screen.getByRole('combobox');
const list = () => screen.getByRole('listbox');
const active = () => combobox().getAttribute('aria-activedescendant');
const activeText = () => document.getElementById(active() ?? '')?.textContent;

test('is a labelled combobox that shows the chosen option and lists the options when open', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} defaultValue="indoor" />);

  const trigger = screen.getByRole('combobox', { name: 'Tag' });
  expect(trigger).toHaveTextContent('Indoor');
  expect(trigger).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryAllByRole('option')).toHaveLength(0);

  await user.click(trigger);

  expect(trigger).toHaveAttribute('aria-expanded', 'true');
  expect(trigger).toHaveAttribute('aria-controls', list().id);
  expect(trigger).toHaveAttribute('aria-haspopup', 'listbox');
  expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual(
    OPTIONS.map((option) => option.label),
  );
  const selected = screen.getByRole('option', { name: 'Indoor' });
  expect(selected).toHaveAttribute('aria-selected', 'true');
  expect(screen.getByRole('option', { name: 'Yard' })).toHaveAttribute('aria-selected', 'false');
  expect(selected.querySelector('svg')).not.toBeNull();
  expect(trigger).toHaveAttribute('aria-activedescendant', selected.id);
  expect(screen.getByRole('option', { name: 'Gantry' })).toHaveAttribute('aria-disabled', 'true');
  expect(list()).toHaveAccessibleName('Tag');
});

test('reports the chosen option with the value in target.value', async () => {
  const onChange = vi.fn();
  render(<Select label="Tag" options={OPTIONS} onChange={onChange} name="tag" />);

  await chooseOption('Tag', 'Gate');

  expect(combobox()).toHaveTextContent('Gate');
  expect(onChange).toHaveBeenCalledOnce();
  expect(onChange.mock.calls[0]?.[0]).toMatchObject({ target: { value: 'gate', name: 'tag' } });
  expect(combobox()).toHaveAttribute('aria-expanded', 'false');
  expect(combobox()).toHaveFocus();
});

test('a controlled select shows the value it is given and does not report the same value again', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  const { rerender } = render(
    <Select label="Tag" options={OPTIONS} value="yard" onChange={onChange} />,
  );
  expect(combobox()).toHaveTextContent('Yard');

  await chooseOption('Tag', 'Yard', user);
  expect(onChange).not.toHaveBeenCalled();

  await chooseOption('Tag', 'Gate', user);
  expect(onChange).toHaveBeenCalledOnce();
  expect(combobox()).toHaveTextContent('Yard');

  rerender(<Select label="Tag" options={OPTIONS} value="gate" onChange={onChange} />);
  expect(combobox()).toHaveTextContent('Gate');
});

test('a hidden input carries the name and the value for a form', async () => {
  const user = userEvent.setup();
  const { container } = render(
    <form>
      <Select label="Tag" options={OPTIONS} name="tag" defaultValue="outdoor" />
    </form>,
  );
  const form = container.querySelector('form');
  expect(new FormData(form ?? undefined).get('tag')).toBe('outdoor');

  await chooseOption('Tag', 'Yard', user);

  expect(new FormData(form ?? undefined).get('tag')).toBe('yard');
});

test.each([
  ['Enter', '{Enter}'],
  ['Space', ' '],
  ['Alt+Down', '{Alt>}{ArrowDown}{/Alt}'],
  ['Down', '{ArrowDown}'],
  ['Up', '{ArrowUp}'],
])('opens with %s', async (_name, keys) => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} defaultValue="indoor" />);
  await user.tab();

  await user.keyboard(keys);

  expect(combobox()).toHaveAttribute('aria-expanded', 'true');
  expect(activeText()).toBe('Indoor');
});

test('opens on the first option when nothing matches the value', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} value="none" />);
  await user.tab();

  await user.keyboard('{Enter}');

  expect(activeText()).toBe('Outdoor');
});

test('moves with the arrows, Home and End, and skips a disabled option', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} defaultValue="indoor" />);
  await user.tab();
  await user.keyboard('{Enter}');

  await user.keyboard('{ArrowDown}');
  expect(activeText()).toBe('Gate');
  await user.keyboard('{ArrowUp}');
  expect(activeText()).toBe('Indoor');
  await user.keyboard('{End}');
  expect(activeText()).toBe('Yard');
  await user.keyboard('{ArrowDown}');
  expect(activeText()).toBe('Yard');
  await user.keyboard('{Home}');
  expect(activeText()).toBe('Outdoor');
  await user.keyboard('{ArrowUp}');
  expect(activeText()).toBe('Outdoor');
});

test('Enter and Space choose the active option', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Select label="Tag" options={OPTIONS} onChange={onChange} />);
  await user.tab();

  await user.keyboard('{Enter}{ArrowDown}{Enter}');
  expect(combobox()).toHaveTextContent('Indoor');
  expect(combobox()).toHaveAttribute('aria-expanded', 'false');

  await user.keyboard(' {End} ');
  expect(combobox()).toHaveTextContent('Yard');
  expect(onChange).toHaveBeenCalledTimes(2);
});

test('typing letters jumps to the matching option, and a repeated letter goes on to the next', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    render(<Select label="Tag" options={OPTIONS} defaultValue="outdoor" />);
    await user.tab();
    await user.keyboard('{Enter}');

    await user.keyboard('y');
    expect(activeText()).toBe('Yard');

    act(() => {
      vi.advanceTimersByTime(600);
    });
    await user.keyboard('in');
    expect(activeText()).toBe('Indoor');

    act(() => {
      vi.advanceTimersByTime(600);
    });
    await user.keyboard('g');
    expect(activeText()).toBe('Gate');
  } finally {
    vi.useRealTimers();
  }
});

test('typing a letter on the closed select opens the list at the match', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} defaultValue="outdoor" />);
  await user.tab();

  await user.keyboard('y');

  expect(combobox()).toHaveAttribute('aria-expanded', 'true');
  expect(activeText()).toBe('Yard');
});

test('Escape closes the list and keeps the old value, and goes no further', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  const outer = vi.fn();
  render(
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions -- a stand-in for a dialog
    <div onKeyDown={outer}>
      <Select label="Tag" options={OPTIONS} defaultValue="indoor" onChange={onChange} />
    </div>,
  );
  await user.tab();
  await user.keyboard('{Enter}{ArrowDown}');

  await user.keyboard('{Escape}');

  expect(combobox()).toHaveAttribute('aria-expanded', 'false');
  expect(combobox()).toHaveTextContent('Indoor');
  expect(combobox()).toHaveFocus();
  expect(onChange).not.toHaveBeenCalled();
  expect(outer.mock.calls.map(([event]) => (event as KeyboardEvent).key)).not.toContain('Escape');

  await user.keyboard('{Escape}');
  expect(outer.mock.calls.map(([event]) => (event as KeyboardEvent).key)).toContain('Escape');
});

test('Tab chooses the active option and moves on', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <>
      <Select label="Tag" options={OPTIONS} onChange={onChange} />
      <button type="button">Next</button>
    </>,
  );
  await user.tab();
  await user.keyboard('{Enter}{ArrowDown}');

  await user.tab();

  expect(combobox()).toHaveTextContent('Indoor');
  expect(onChange).toHaveBeenCalledOnce();
  expect(combobox()).toHaveAttribute('aria-expanded', 'false');
  expect(screen.getByRole('button', { name: 'Next' })).toHaveFocus();
});

test('a click outside closes the list and keeps the value', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <>
      <Select label="Tag" options={OPTIONS} onChange={onChange} />
      <p>Elsewhere</p>
    </>,
  );
  await user.click(combobox());
  expect(combobox()).toHaveAttribute('aria-expanded', 'true');

  await user.click(screen.getByText('Elsewhere'));

  expect(combobox()).toHaveAttribute('aria-expanded', 'false');
  expect(onChange).not.toHaveBeenCalled();
});

test('a click on the combobox again closes the list', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} />);

  await user.click(combobox());
  await user.click(combobox());

  expect(combobox()).toHaveAttribute('aria-expanded', 'false');
});

test('a disabled option cannot be chosen with the pointer', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Select label="Tag" options={OPTIONS} onChange={onChange} />);
  await user.click(combobox());

  await user.click(screen.getByRole('option', { name: 'Gantry' }));

  expect(onChange).not.toHaveBeenCalled();
});

test('is reached with Tab, and keeps its name with a hidden label and can be disabled', async () => {
  const user = userEvent.setup();
  render(
    <>
      <Select label="Tag" options={OPTIONS} />
      <Select label="Cameras" hideLabel options={OPTIONS} disabled />
    </>,
  );

  await user.tab();

  expect(screen.getByRole('combobox', { name: 'Tag' })).toHaveFocus();
  expect(screen.getByRole('combobox', { name: 'Cameras' })).toBeDisabled();
  await user.click(screen.getByRole('combobox', { name: 'Cameras' }));
  expect(screen.getByRole('combobox', { name: 'Cameras' })).toHaveAttribute(
    'aria-expanded',
    'false',
  );
});

test('renders the outline and the filled variant', () => {
  const { rerender } = render(<Select label="Tag" options={OPTIONS} />);
  const box = () => screen.getByRole('combobox').parentElement;
  expect(box()).toHaveClass(cssClass(styles, 'select'));
  expect(box()).not.toHaveClass(cssClass(styles, 'filled'));

  rerender(<Select label="Tag" options={OPTIONS} variant="filled" />);
  expect(box()).toHaveClass(cssClass(styles, 'filled'));
});

test('says it is refused and what describes it', () => {
  render(
    <>
      <Select label="Tag" options={OPTIONS} invalid describedBy="why" />
      <p id="why">Refused.</p>
    </>,
  );

  expect(combobox()).toHaveAttribute('aria-invalid', 'true');
  expect(combobox()).toHaveAccessibleDescription('Refused.');
});

test('has no accessibility violations, closed or open', async () => {
  const user = userEvent.setup();
  const { container } = render(<Select label="Tag" options={OPTIONS} defaultValue="indoor" />);
  expect(await violations(container)).toEqual([]);

  await user.click(combobox());

  expect(await violations(container)).toEqual([]);
  expect(within(list()).getAllByRole('option')).toHaveLength(OPTIONS.length);
});

const GROUPED = [
  { value: 'all', label: 'All events', group: 'system', groupLabel: null },
  { value: 'det', label: 'Detections', group: 'system', groupLabel: null },
  { value: 'drive', label: 'Dune', group: 'mine', groupLabel: 'Mine' },
  { value: 'alarms', label: 'Camera alarms', group: 'shared', groupLabel: 'Shared' },
];

test('grouped options stand in labelled groups, a hairline between, the keys walk across them', async () => {
  const onChange = vi.fn();
  const { container } = render(
    <Select label="Show" options={GROUPED} value="drive" onChange={onChange} />,
  );
  await userEvent.click(screen.getByRole('combobox', { name: 'Show' }));
  const listbox = screen.getByRole('listbox');
  const groups = within(listbox).getAllByRole('group');
  expect(groups.map((group) => group.getAttribute('aria-label'))).toEqual([null, 'Mine', 'Shared']);
  // The selected one stays in its place.
  expect(
    within(listbox)
      .getAllByRole('option')
      .map((option) => option.textContent),
  ).toEqual(['All events', 'Detections', 'Dune', 'Camera alarms']);
  expect(within(listbox).getByRole('option', { name: 'Dune' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await userEvent.keyboard('{ArrowDown}{Enter}');
  expect(onChange.mock.calls.at(-1)?.[0]).toMatchObject({ target: { value: 'alarms' } });
  expect(await violations(container)).toEqual([]);
});
