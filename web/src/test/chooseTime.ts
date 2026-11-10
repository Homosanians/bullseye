import { screen } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import { chooseOption } from './chooseOption';

/** The Events page's Time field (`TimeMenu`), by the words it shows after "Time:". */
export const timeField = () => screen.getByRole('button', { name: /^Time:/ });

/**
 * Chooses a quick range in the Events page's time menu the way a person does: opens the menu
 * from the Time field when it is closed, and picks the preset from its Quick ranges.
 */
export async function chooseTime(preset: string, user: UserEvent = userEvent.setup()) {
  if (screen.queryByRole('dialog', { name: 'Time' }) === null) await user.click(timeField());
  await chooseOption('Quick ranges', preset, user);
}
