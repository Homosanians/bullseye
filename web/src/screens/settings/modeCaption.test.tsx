import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { PROBLEM_FORBIDDEN, type ModeSettingValues } from '../../api/types';
import { ModeAutotrackCard, withChoice } from './ModeAutotrackCard';
import { ModeCaption } from './ModeCaption';

function client(stored: Record<string, ModeSettingValues>, refuse = false) {
  const getModeSettings = vi.fn((mode: string) =>
    refuse
      ? Promise.reject(
          new ApiError({ type: PROBLEM_FORBIDDEN, title: 'You may not do this', status: 403 }),
        )
      : Promise.resolve({ mode, values: { ...stored[mode] } }),
  );
  const saveModeSettings = vi.fn((mode: string, values: ModeSettingValues) => {
    stored[mode] = values;
    return Promise.resolve({ mode, values });
  });
  const api = { getModeSettings, saveModeSettings } as unknown as ApiClient;
  return { api, getModeSettings, saveModeSettings };
}

function caption(api: ApiClient) {
  return render(
    <ApiContext value={api}>
      <p data-testid="line">
        <ModeCaption path="autotrack.enabled" />
      </p>
    </ApiContext>,
  );
}

test('shows mode values with link', async () => {
  const { api } = client({
    home: { 'autotrack.enabled': false },
    away: { 'autotrack.enabled': true },
  });
  caption(api);

  const link = await screen.findByRole('link', { name: 'Set in Modes' });
  expect(link).toHaveAttribute('href', '#/settings/modes');
  const line = screen.getByTestId('line');
  expect(line).toHaveTextContent('Home: off, Away: on. Set in Modes');
  expect(line.textContent).not.toContain('·');
});

test('a mode that leaves the value alone is not named', async () => {
  caption(client({ home: {}, away: { 'autotrack.enabled': true } }).api);

  await screen.findByRole('link', { name: 'Set in Modes' });
  expect(screen.getByTestId('line')).toHaveTextContent('Away: on. Set in Modes');
  expect(screen.getByTestId('line')).not.toHaveTextContent('Home');
});

test('no line when no mode sets the value, or for a reader who may not read the modes', async () => {
  const unset = client({ home: {}, away: {} });
  const { unmount } = caption(unset.api);
  await waitFor(() => {
    expect(unset.getModeSettings).toHaveBeenCalledTimes(2);
  });
  expect(screen.getByTestId('line')).toBeEmptyDOMElement();
  unmount();

  const refused = client({ away: { 'autotrack.enabled': true } }, true);
  caption(refused.api);
  await waitFor(() => {
    expect(refused.getModeSettings).toHaveBeenCalled();
  });
  expect(screen.getByTestId('line')).toBeEmptyDOMElement();
});

test('As usual takes the value out of the mode', () => {
  expect(withChoice({ 'autotrack.enabled': true }, 'usual')).toEqual({});
  expect(withChoice({}, 'off')).toEqual({ 'autotrack.enabled': false });
});

test('the card saves only the mode that changed, and the caption follows at once', async () => {
  const { api, saveModeSettings } = client({ home: {}, away: {} });
  render(
    <ApiContext value={api}>
      <ModeAutotrackCard />
      <p data-testid="line">
        <ModeCaption path="autotrack.enabled" />
      </p>
    </ApiContext>,
  );
  const away = await screen.findByRole('radiogroup', { name: 'Automatic autotrack in Away' });
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();

  await userEvent.click(within(away).getByRole('radio', { name: 'On' }));
  expect(save).toBeEnabled();
  await userEvent.click(save);

  expect(saveModeSettings).toHaveBeenCalledTimes(1);
  expect(saveModeSettings).toHaveBeenCalledWith('away', { 'autotrack.enabled': true });
  await waitFor(() => {
    expect(save).toBeDisabled();
  });
  expect(screen.getByTestId('line')).toHaveTextContent('Away: on. Set in Modes');
});
