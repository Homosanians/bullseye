import { screen, within } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';

/**
 * Chooses an option of a design-system Select the way a person does: opens the list with a
 * click on the combobox and clicks the option. The place to change if the interaction does.
 */
export async function chooseOption(
  label: string | RegExp,
  optionText: string,
  user: UserEvent = userEvent.setup(),
): Promise<void> {
  const combobox = screen.getByRole('combobox', { name: label });
  await user.click(combobox);
  const listbox = document.getElementById(combobox.getAttribute('aria-controls') ?? '');
  if (!listbox) throw new Error(`The combobox "${String(label)}" has no list.`);
  await user.click(within(listbox).getByRole('option', { name: optionText }));
}
