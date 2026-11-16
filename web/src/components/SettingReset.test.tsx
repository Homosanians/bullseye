import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Archive } from 'lucide-react';
import { expect, test, vi } from 'vitest';
import { SettingNote, SettingRow, SettingSubheading } from './SettingRow';

test('a row offers no reset unless it is given one', () => {
  render(
    <SettingRow label="Total days" info="How long it is kept.">
      {(ids) => <input id={ids.controlId} />}
    </SettingRow>,
  );
  expect(screen.queryByRole('button', { name: /^Reset|^Use the global/ })).toBeNull();
});

test('the reset sits on the label line, after the info tip and before the badge, as a named button', async () => {
  const user = userEvent.setup();
  const onReset = vi.fn();
  render(
    <SettingRow
      label="Total days"
      info="How long it is kept."
      badge={<span>Labs</span>}
      reset={{
        text: 'Reset to default: 30 days',
        name: 'Reset Total days to default: 30 days',
        onReset,
      }}
    >
      {(ids) => <input id={ids.controlId} />}
    </SettingRow>,
  );
  const reset = screen.getByRole('button', { name: 'Reset Total days to default: 30 days' });
  expect(reset).toHaveAttribute('title', 'Reset to default: 30 days');

  const line = reset.parentElement as HTMLElement;
  const kids = Array.from(line.children);
  const tip = screen.getByRole('button', { name: 'More about Total days' });
  expect(kids.indexOf(reset)).toBe(kids.indexOf(tip.parentElement as HTMLElement) + 1);
  expect(kids[kids.indexOf(reset) + 1]).toHaveTextContent('Labs');
  // The label's text stays the label: the button is not inside it.
  expect(screen.getByLabelText('Total days')).toBeInTheDocument();
  expect(line.querySelector('label')).not.toContainElement(reset);

  await user.click(reset);
  expect(onReset).toHaveBeenCalledOnce();
});

test('a setting note is secondary text, with an optional decorative mark', () => {
  render(<SettingNote icon={Archive}>Cameras use the global settings.</SettingNote>);
  const note = screen.getByText('Cameras use the global settings.').closest('p');
  expect(note).toHaveAttribute('data-setting-note');
  expect(note?.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
});

test("a heading with a setting's path is that setting's one title: its mark, its reset, found by path", async () => {
  const onReset = vi.fn();
  const { container } = render(
    <SettingSubheading
      path="detection.model"
      marked
      reset={{ text: 'Reset to default', name: 'Reset Object detection models', onReset }}
    >
      Object detection models
    </SettingSubheading>,
  );
  const row = container.querySelector('[data-setting-path="detection.model"]');
  expect(row).not.toBeNull();
  expect(row?.querySelector('[data-setting-mark="shown"]')).not.toBeNull();
  expect(row?.querySelector('[id$="-label"]')).toHaveTextContent('Object detection models');
  await userEvent.click(screen.getByRole('button', { name: 'Reset Object detection models' }));
  expect(onReset).toHaveBeenCalledOnce();
});

test('a plain heading is no setting: no path, no label id', () => {
  const { container } = render(<SettingSubheading>Advanced</SettingSubheading>);
  expect(container.querySelector('[data-setting-path]')).toBeNull();
  expect(container.querySelector('[id$="-label"]')).toBeNull();
});
