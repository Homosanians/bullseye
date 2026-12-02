import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { ActionLinks, StatusText } from './ActionLinks';
import { Callout } from './Callout';
import { Checkbox } from './Checkbox';
import { CheckboxTree } from './CheckboxTree';
import { ChipInput } from './ChipInput';
import { Collapsible } from './Collapsible';
import { InfoTip, TIP_CLOSE_DELAY_MS } from './InfoTip';
import { NumberField } from './NumberField';
import { RadioGroup } from './Radio';
import { SegmentedControl } from './SegmentedControl';
import { Select } from './Select';
import { Severity } from './Severity';
import { cssClass } from '../test/cssClass';
import severityStyles from './Severity.module.css';
import actionStyles from './ActionLinks.module.css';
import { Slider } from './Slider';
import { Switch } from './Switch';

test('a switch is a named switch that reads out its state and flips on Space', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [on, setOn] = useState(false);
    return <Switch label="Keep high quality for fewer days" checked={on} onChange={setOn} />;
  }
  render(<Harness />);

  const control = screen.getByRole('switch', { name: 'Keep high quality for fewer days' });
  expect(control).not.toBeChecked();
  control.focus();
  await user.keyboard(' ');
  expect(control).toBeChecked();
  await user.click(control);
  expect(control).not.toBeChecked();
});

test('an info tip is a button whose description is the tip, shown on focus and hover, closed by Escape', async () => {
  const user = userEvent.setup();
  render(<InfoTip about="Total days">How long anything recorded is kept.</InfoTip>);

  const button = screen.getByRole('button', { name: 'More about Total days' });
  expect(button).toHaveAccessibleDescription('How long anything recorded is kept.');
  const tip = () => screen.getByRole('tooltip', { hidden: true });
  expect(tip()).not.toHaveAttribute('data-open');

  await user.tab();
  expect(button).toHaveFocus();
  expect(tip()).toHaveAttribute('data-open');
  await user.keyboard('{Escape}');
  expect(tip()).not.toHaveAttribute('data-open');

  await user.tab();
  expect(tip()).not.toHaveAttribute('data-open');
  await user.hover(button);
  expect(tip()).toHaveAttribute('data-open');
  await user.unhover(button);
  // It stays a moment, so the pointer can cross to it, then goes.
  expect(tip()).toHaveAttribute('data-open');
  await waitFor(() => {
    expect(tip()).not.toHaveAttribute('data-open');
  });
});

test('an open tip can be hovered: the pointer may move from the button onto the tip', async () => {
  const user = userEvent.setup();
  render(<InfoTip about="Days">A long text to read.</InfoTip>);
  const button = screen.getByRole('button', { name: 'More about Days' });
  const tip = () => screen.getByRole('tooltip', { hidden: true });

  await user.hover(button);
  await user.unhover(button);
  await user.hover(tip());
  await new Promise((resolve) => setTimeout(resolve, TIP_CLOSE_DELAY_MS + 50));
  expect(tip()).toHaveAttribute('data-open');
  await user.unhover(tip());
  await waitFor(() => {
    expect(tip()).not.toHaveAttribute('data-open');
  });
});

test('a click or tap toggles the tip, and a press elsewhere closes it', async () => {
  const user = userEvent.setup();
  render(
    <>
      <InfoTip about="Days">Text.</InfoTip>
      <button type="button">Elsewhere</button>
    </>,
  );
  const button = screen.getByRole('button', { name: 'More about Days' });
  const tip = () => screen.getByRole('tooltip', { hidden: true });

  // A touch: no hover before the press.
  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).toHaveAttribute('data-open');
  await user.pointer({
    keys: '[TouchA]',
    target: screen.getByRole('button', { name: 'Elsewhere' }),
  });
  expect(tip()).not.toHaveAttribute('data-open');
  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).toHaveAttribute('data-open');
  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).not.toHaveAttribute('data-open');
});

test('every control kind takes a refusal: marked invalid and described by the error', () => {
  render(
    <>
      <p id="why">Refused.</p>
      <Switch label="S" checked={false} onChange={vi.fn()} invalid describedBy="why" />
      <RadioGroup
        label="R"
        options={[{ value: 'a', label: 'A' }]}
        value="a"
        onChange={vi.fn()}
        invalid
        describedBy="why"
      />
      <SegmentedControl
        label="G"
        options={[{ value: 'a', label: 'A' }]}
        value="a"
        onChange={vi.fn()}
        invalid
        describedBy="why"
      />
      <Checkbox label="C" invalid describedBy="why" />
      <Select label="L" options={[{ value: 'a', label: 'A' }]} invalid describedBy="why" />
      <ChipInput label="K" values={[]} onChange={vi.fn()} invalid describedBy="why" />
      <NumberField label="N" value="1" onChange={vi.fn()} invalid describedBy="why" />
    </>,
  );
  const controls = [
    screen.getByRole('switch', { name: 'S' }),
    screen.getByRole('radiogroup', { name: 'R' }),
    screen.getByRole('radiogroup', { name: 'G' }),
    screen.getByRole('checkbox', { name: 'C' }),
    screen.getByRole('combobox', { name: 'L' }),
    screen.getByRole('textbox', { name: 'K' }),
    screen.getByRole('spinbutton', { name: 'N' }),
  ];
  for (const control of controls) {
    expect(control).toHaveAttribute('aria-invalid', 'true');
    expect(control).toHaveAccessibleDescription(expect.stringContaining('Refused.'));
  }
});

test('the Escape that closes a tip goes no further', () => {
  const outer = vi.fn();
  render(
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div onKeyDown={outer}>
      <InfoTip about="Days">Text.</InfoTip>
    </div>,
  );
  const button = screen.getByRole('button', { name: 'More about Days' });
  fireEvent.focus(button);
  fireEvent.keyDown(button, { key: 'Escape' });
  expect(outer).not.toHaveBeenCalled();
});

test('a number field shows its unit as part of its description and steps with its buttons', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(
    <NumberField label="Total days" value="30" unit="days" min={1} max={31} onChange={onChange} />,
  );

  const field = screen.getByRole('spinbutton', { name: 'Total days' });
  expect(field).toHaveAccessibleDescription('days');
  expect(screen.getByRole('button', { name: 'Increase Total days' })).toHaveAttribute(
    'tabindex',
    '-1',
  );
  await user.click(screen.getByRole('button', { name: 'Increase Total days' }));
  expect(onChange).toHaveBeenLastCalledWith('31');
  await user.click(screen.getByRole('button', { name: 'Decrease Total days' }));
  expect(onChange).toHaveBeenLastCalledWith('29');
});

test('a number field stops at its bounds and marks an error with its message', () => {
  render(
    <NumberField
      label="Share"
      value="100"
      unit="%"
      max={100}
      error="Too much."
      onChange={vi.fn()}
    />,
  );
  expect(screen.getByRole('button', { name: 'Increase Share' })).toBeDisabled();
  const field = screen.getByRole('spinbutton', { name: 'Share' });
  expect(field).toHaveAttribute('aria-invalid', 'true');
  expect(field).toHaveAccessibleDescription('% Too much.');
});

test('a number field steps from its minimum when it is empty', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<NumberField label="Days" value="" min={1} onChange={onChange} />);
  await user.click(screen.getByRole('button', { name: 'Increase Days' }));
  expect(onChange).toHaveBeenCalledWith('2');
});

test('a chip input adds on Enter and comma, once each, and removes with Backspace and the chip button', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [values, setValues] = useState<string[]>(['person']);
    return <ChipInput label="Kinds" values={values} onChange={setValues} />;
  }
  render(<Harness />);
  const input = screen.getByRole('textbox', { name: 'Kinds' });

  await user.type(input, 'vehicle{Enter}face,person{Enter}');
  expect(
    screen.getAllByRole('button', { name: /^Remove / }).map((b) => b.textContent),
  ).toHaveLength(3);
  expect(screen.getByText('face')).toBeInTheDocument();

  await user.keyboard('{Backspace}');
  expect(screen.queryByText('face')).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Remove person' }));
  expect(screen.queryByText('person')).not.toBeInTheDocument();
  expect(screen.getByText('vehicle')).toBeInTheDocument();
});

test('a checkbox tree enables a child only under a checked parent and shows the mixed state', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [checked, setChecked] = useState(new Set<string>());
    return (
      <CheckboxTree
        label="Permissions"
        checked={checked}
        onChange={setChecked}
        items={[
          {
            id: 'playback',
            label: 'Playback',
            children: [
              { id: 'download', label: 'Playback download' },
              { id: 'delete', label: 'Delete footage' },
            ],
          },
        ]}
      />
    );
  }
  render(<Harness />);
  const parent = screen.getByRole('checkbox', { name: 'Playback' });
  const download = screen.getByRole('checkbox', { name: 'Playback download' });
  expect(screen.getByRole('group', { name: 'Permissions' })).toBeInTheDocument();
  expect(download).toBeDisabled();

  await user.click(parent);
  expect(download).toBeEnabled();
  await user.click(download);
  expect(parent).toHaveProperty('indeterminate', true);
  await user.click(screen.getByRole('checkbox', { name: 'Delete footage' }));
  expect(parent).toHaveProperty('indeterminate', false);

  await user.click(parent);
  expect(download).not.toBeChecked();
  expect(download).toBeDisabled();
});

test('a checkbox tree that ticks parents lets a child go first and ticks everything above it', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [checked, setChecked] = useState(new Set<string>());
    return (
      <CheckboxTree
        label="Permissions"
        tickParents
        checked={checked}
        onChange={setChecked}
        items={[
          {
            id: 'live',
            label: 'Live',
            children: [
              {
                id: 'playback',
                label: 'Playback',
                children: [{ id: 'download', label: 'Playback download' }],
              },
              { id: 'edit', label: 'Edit device settings' },
            ],
          },
        ]}
      />
    );
  }
  render(<Harness />);
  const live = screen.getByRole('checkbox', { name: 'Live' });
  const playback = screen.getByRole('checkbox', { name: 'Playback' });
  const download = screen.getByRole('checkbox', { name: 'Playback download' });
  const edit = screen.getByRole('checkbox', { name: 'Edit device settings' });
  expect(download).toBeEnabled();

  await user.click(download);
  expect(download).toBeChecked();
  expect(playback).toBeChecked();
  expect(live).toBeChecked();
  expect(edit).not.toBeChecked();

  await user.click(playback);
  expect(download).not.toBeChecked();
  expect(live).toBeChecked();
  await user.click(live);
  expect(playback).not.toBeChecked();
});

test('a checkbox tree as a table: one header row with the name first, its own box in a column, a box that follows another, and a cell of words', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [detect, setDetect] = useState(new Set(['cam', 'cam.motion']));
    const [alert, setAlert] = useState(new Set<string>());
    return (
      <CheckboxTree
        label="Types"
        tickParents
        nameHeading="Type"
        heading={{ label: 'Detect' }}
        checked={detect}
        onChange={setDetect}
        columns={[
          {
            key: 'keep',
            label: 'Keep footage',
            short: 'Keep',
            checked: alert,
            onChange: setAlert,
            disabled: (item) => item.id.startsWith('cam'),
          },
          {
            key: 'alert',
            label: 'Alert',
            checked: alert,
            onChange: setAlert,
            headAfter: <span>mark</span>,
            cell: (item) => (item.id === 'ours' ? <a href="#/zones">By zone</a> : undefined),
          },
        ]}
        items={[
          {
            id: 'cam',
            label: 'Camera',
            fold: 'open',
            children: [{ id: 'cam.motion', label: 'Motion' }],
          },
          { id: 'ours', label: 'Ours', children: [{ id: 'ours.person', label: 'Person' }] },
        ]}
      />
    );
  }
  render(<Harness />);
  const tree = screen.getByRole('group', { name: 'Types' });
  // One header row, the name first and the columns in order, in their short words (the whole
  // header in a title); the header's extra after its label.
  expect(tree.firstElementChild?.textContent).toBe('TypeDetectKeepAlertmark');
  expect(screen.getByText('Keep')).toHaveAttribute('title', 'Keep footage');
  // The fold chevron leads the name, in its cell (a tree's twisty), rather than keeping a column
  // of its own; the name's (i) follows the words.
  const fold = screen.getByRole('button', { name: 'Fold Camera' });
  expect(screen.getByText('Camera').parentElement).toContainElement(fold);
  expect(fold.nextElementSibling).toBe(screen.getByText('Camera'));
  expect(screen.getByText('Camera')).toHaveAttribute('title', 'Camera');

  // The name is a label of the Detect box, which sits in its column.
  await user.click(screen.getByText('Motion'));
  expect(screen.getByRole('checkbox', { name: 'Detect Motion' })).not.toBeChecked();

  // A box that follows another column: shown, not changed here.
  await user.click(screen.getByRole('checkbox', { name: 'Alert Motion' }));
  expect(screen.getByRole('checkbox', { name: 'Keep footage Motion' })).toBeChecked();
  expect(screen.getByRole('checkbox', { name: 'Keep footage Motion' })).toBeDisabled();

  // A cell of words in place of the box, on its row only.
  expect(screen.getByRole('link', { name: 'By zone' })).toHaveAttribute('href', '#/zones');
  expect(screen.queryByRole('checkbox', { name: 'Alert all Ours' })).toBeNull();
  expect(screen.getByRole('checkbox', { name: 'Alert Person' })).toBeEnabled();
});

test('a checkbox with an info tip keeps the tip out of its name', () => {
  render(<Checkbox label="Heatmap" after={<InfoTip about="Heatmap">Shows where.</InfoTip>} />);
  expect(screen.getByRole('checkbox', { name: 'Heatmap' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'More about Heatmap' })).toBeInTheDocument();
});

test('a collapsible section opens and closes from its heading button', async () => {
  const user = userEvent.setup();
  render(
    <Collapsible title="Advanced">
      <p>Hidden content</p>
    </Collapsible>,
  );
  const toggle = screen.getByRole('button', { name: 'Advanced' });
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryByText('Hidden content')).not.toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Advanced' })).toContainElement(toggle);

  await user.click(toggle);
  expect(toggle).toHaveAttribute('aria-expanded', 'true');
  expect(screen.getByText('Hidden content')).toBeVisible();
  expect(toggle).toHaveAttribute(
    'aria-controls',
    screen.getByText('Hidden content').parentElement?.id,
  );
});

test('severity is read out in words and fills its segments up to the level', () => {
  const { container } = render(<Severity level={3} />);
  expect(screen.getByRole('img', { name: 'Severity: Warning, 3 of 4' })).toBeInTheDocument();
  expect(container.querySelectorAll(`.${cssClass(severityStyles, 'filled')}`)).toHaveLength(3);
});

test('action links sit in a group with dividers; status words carry their tone', () => {
  render(
    <>
      <ActionLinks label="Cameras">
        <button type="button">Create new</button>
        <button type="button">Manage</button>
      </ActionLinks>
      <StatusText tone="danger">Offline</StatusText>
    </>,
  );
  expect(screen.getByRole('group', { name: 'Cameras' })).toHaveTextContent('Create newManage');
  expect(screen.getByText('Offline')).toHaveClass(cssClass(actionStyles, 'danger'));
});

test('a callout holds its text and an inline action', () => {
  render(
    <Callout tone="warning" action={<a href="#/settings/storage">Storage settings</a>}>
      The limit holds fewer days.
    </Callout>,
  );
  expect(screen.getByText('The limit holds fewer days.')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Storage settings' })).toBeInTheDocument();
});

test('an inline slider reads its label out and shows the value beside the track', () => {
  render(
    <Slider
      label="Sensitivity"
      layout="inline"
      value={40}
      onChange={vi.fn()}
      formatValue={(v) => `${v}%`}
    />,
  );
  expect(screen.getByRole('slider', { name: 'Sensitivity' })).toHaveAttribute(
    'aria-valuetext',
    '40%',
  );
  expect(screen.getByText('40%')).toBeInTheDocument();
});
