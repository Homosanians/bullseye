import { within } from '@testing-library/react';

/** What a reset button is called: "Reset Total days to default: 30 days", "Use the global value for Total days: 30 days". */
export const RESET_NAME = /^(Reset .* to default|Use the global value for )/;

/** The row of a setting, found by its label (the row's label text, exactly). */
export function settingRow(container: HTMLElement, label: string): HTMLElement {
  const text = within(container)
    .getAllByText(label, { selector: 'label, span' })
    .find((element) => element.closest('[data-setting-row]') !== null);
  const row = text?.closest<HTMLElement>('[data-setting-row]');
  if (!row) throw new Error(`No setting row is labelled "${label}".`);
  return row;
}

/**
 * The reset button of the row labelled `label` (null when it shows none). The button's name does
 * not carry the label, so the row is found first. Pass `name` to also check what it says.
 */
export function resetButton(
  container: HTMLElement,
  label: string,
  name: string | RegExp = RESET_NAME,
): HTMLElement | null {
  return within(settingRow(container, label)).queryByRole('button', { name });
}

/** Like `resetButton`, but throws when the row shows none. */
export function getResetButton(
  container: HTMLElement,
  label: string,
  name: string | RegExp = RESET_NAME,
): HTMLElement {
  const button = resetButton(container, label, name);
  if (!button) throw new Error(`The row "${label}" shows no reset button named ${String(name)}.`);
  return button;
}
