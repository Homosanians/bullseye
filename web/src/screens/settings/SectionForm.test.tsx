import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { SearchField } from '../../components/SearchField';
import { SectionForm } from './SectionForm';
import type { SettingsScope } from './useSettingsScope';

test('Enter saves from a field of the form, never from a search in it', async () => {
  const user = userEvent.setup();
  const save = vi.fn();
  render(
    <SectionForm
      name="Retention"
      scope={{ save } as unknown as SettingsScope}
      warnUnreadable={false}
    >
      <input aria-label="Age limit" />
      <SearchField label="Filter cameras" />
    </SectionForm>,
  );

  await user.type(screen.getByRole('searchbox', { name: 'Filter cameras' }), 'Ga{Enter}');
  expect(save).not.toHaveBeenCalled();

  await user.type(screen.getByRole('textbox', { name: 'Age limit' }), '30{Enter}');
  expect(save).toHaveBeenCalledTimes(1);
});
