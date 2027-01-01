import {
  act,
  fireEvent,
  render,
  renderHook,
  screen,
  waitFor,
  within,
} from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { ApiError, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { PROBLEM_BEYOND_PRESET, PROBLEM_SETTINGS_UNREADABLE } from '../api/types';
import { AsAdmin } from '../test/asAdmin';
import { chooseOption } from '../test/chooseOption';
import { slowServer } from '../test/slowServer';
import { AudioEncoderCard } from './audio/AudioEncoderCard';
import { MailServerCard } from './settings/MailServerCard';
import { ModeAutotrackCard } from './settings/ModeAutotrackCard';
import { ModesSection } from './settings/ModesSection';
import { MyEmailRow } from './settings/NotificationsSection';
import { StreamTunePanel } from './StreamTune';
import { useSettingsScope } from './settings/useSettingsScope';
import { useZoneDraft } from './zones/zoneDraft';

/*
 * A card that stays on screen while it saves can be changed meanwhile. The answer is what was sent, so
 * what was changed since stays, and is still to be saved.
 */

const around =
  (api: ApiClient) =>
  ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <AsAdmin>{children}</AsAdmin>
    </ApiContext>
  );
const show = (api: ApiClient, ui: ReactNode) => {
  render(ui, { wrapper: around(api) });
  return userEvent.setup();
};
const button = (name: string) => screen.getByRole('button', { name });

test('a setting changed again while its first change is being saved keeps the newer value', async () => {
  const path = 'events.pre_roll';
  const { api, answer } = slowServer('updateSettings');
  const { result } = renderHook(
    () =>
      useSettingsScope({
        layer: 'global',
        load: () => api.getSettings(),
        update: (request) => api.updateSettings(request),
        ownPaths: [path],
        inheritedValue: () => undefined,
      }),
    { wrapper: around(api) },
  );
  await waitFor(() => {
    expect(result.current.settings).not.toBeNull();
  });
  const change = (wire: number) => {
    act(() => {
      result.current.setDraft(path, { wire, complete: true });
    });
  };
  change(7);
  act(() => {
    result.current.save();
  });
  change(9);
  await answer();
  expect(result.current.stored(path)?.value).toBe(7);
  expect(result.current.draft[path]?.wire).toBe(9);
  expect(result.current.changed()).toEqual([path]);
});

test.each([
  ['the jurisdiction preset', PROBLEM_BEYOND_PRESET, 'confirmBeyondPreset'],
  ['settings that cannot be read', PROBLEM_SETTINGS_UNREADABLE, 'discardUnreadable'],
] as const)(
  'a confirmation about %s saves what was sent, and what was changed since stays unsaved',
  async (_, type, confirm) => {
    const [asked, other] = ['events.pre_roll', 'events.post_roll'];
    const { api, sent, answer, refuse } = slowServer('updateSettings');
    const { result } = renderHook(
      () =>
        useSettingsScope({
          layer: 'global',
          load: () => api.getSettings(),
          update: (request) => api.updateSettings(request),
          ownPaths: [asked, other],
          inheritedValue: () => undefined,
        }),
      { wrapper: around(api) },
    );
    await waitFor(() => {
      expect(result.current.settings).not.toBeNull();
    });
    const change = (path: string, wire: number) => {
      act(() => {
        result.current.setDraft(path, { wire, complete: true });
      });
    };
    change(asked, 7);
    change(other, 11);
    act(() => {
      result.current.save();
    });
    change(asked, 9);
    await refuse(new ApiError({ type, title: 'Asked', status: 409 }));
    act(() => {
      result.current[confirm]();
    });
    await answer();
    expect(sent.at(-1)?.[0]).toMatchObject({ values: { [asked]: 7, [other]: 11 } });
    expect(result.current.stored(asked)?.value).toBe(7);
    expect(result.current.draft[asked]?.wire).toBe(9);
    // What nobody touched since is saved.
    expect(result.current.changed()).toEqual([asked]);
  },
);

test('hours painted while the schedule is being saved stay', async () => {
  const { api, answer } = slowServer('saveModeSchedule');
  const user = show(api, <ModesSection />);
  const hour = (name: string) => screen.findByRole('gridcell', { name });
  fireEvent.keyDown(await hour('Monday 00:00'), { key: ' ' });
  await user.click(button('Save'));
  // The next hour, by the keyboard.
  fireEvent.keyDown(await hour('Monday 00:00'), { key: 'ArrowRight' });
  fireEvent.keyDown(await hour('Monday 01:00'), { key: ' ' });
  await answer();
  expect(await hour('Monday 01:00')).toHaveAttribute('aria-selected', 'true');
  expect(button('Save')).toBeEnabled();
});

test('a choice for a mode made while another is being saved stays', async () => {
  const { api, answer } = slowServer('saveModeSettings');
  const user = show(api, <ModeAutotrackCard />);
  const of = (mode: string) =>
    screen.findByRole('radiogroup', { name: `Automatic autotrack in ${mode}` });
  await user.click(within(await of('Away')).getByRole('radio', { name: 'On' }));
  await user.click(button('Save'));
  await user.click(within(await of('Home')).getByRole('radio', { name: 'Off' }));
  await answer();
  expect(within(await of('Home')).getByRole('radio', { name: 'Off' })).toBeChecked();
  expect(button('Save')).toBeEnabled();
});

test('what is typed for the mail server while it is being saved stays', async () => {
  const { api, answer } = slowServer('putMailServer');
  const user = show(api, <MailServerCard />);
  const host = await screen.findByLabelText('Mail host');
  await waitFor(() => {
    expect(host).toBeEnabled();
  });
  await user.type(host, 'mail.example');
  const from = screen.getByLabelText('Mail from address');
  await user.type(from, 'bullseye@example.com');
  await user.click(button('Save'));
  await user.type(host, '.net');
  await answer();
  expect(host).toHaveValue('mail.example.net');
  expect(from).toHaveValue('bullseye@example.com');
  expect(button('Save')).toBeEnabled();
});

test('my e-mail address typed on while it is being saved stays', async () => {
  const { api, answer } = slowServer('putMyEmail');
  const user = show(api, <MyEmailRow />);
  const field = screen.getByLabelText('E-mail address');
  await user.clear(field);
  await user.type(field, 'me@example.co{Enter}');
  await user.type(field, 'm');
  await answer();
  expect(field).toHaveValue('me@example.com');
});

test('a zone drawn or renamed while the zones are being saved stays, and none is made twice', async () => {
  const { api, answer } = slowServer('putZones');
  const { result } = renderHook(() => useZoneDraft('gate'), { wrapper: around(api) });
  act(() => {
    result.current.load();
  });
  await waitFor(() => {
    expect(result.current.status).toBe('ready');
  });
  const before = result.current.zones.length;
  const { version } = result.current;
  act(() => {
    result.current.add();
  });
  const key = result.current.selected ?? '';
  let saved: Promise<boolean> | undefined;
  act(() => {
    saved = result.current.save();
  });
  act(() => {
    result.current.set(key, 'name', 'Porch');
    result.current.add();
  });
  await answer();
  expect(await saved).toBe(true);

  const zones = result.current.zones;
  expect(zones).toHaveLength(before + 2);
  expect(zones[before]).toMatchObject({ key, name: 'Porch' });
  // Known to the server now: the next Save renames it, and makes only the other one.
  expect(zones[before]?.id).not.toBe('');
  expect(zones[before + 1]?.id).toBe('');
  expect(result.current.changed).toBe(true);
  // The form being typed in is not drawn afresh.
  expect(result.current.version).toBe(version);
});

test('a sound setting chosen while another is being applied stays', async () => {
  const { api, answer } = slowServer('putAudioEncoder');
  const user = show(api, <AudioEncoderCard deviceId="gate" role="main" />);
  await screen.findByRole('combobox', { name: 'Main stream audio sample rate' });
  await chooseOption('Main stream audio sample rate', '48 kHz', user);
  await user.click(button('Apply'));
  await chooseOption('Main stream audio bitrate', '128 kbit/s', user);
  await answer();
  expect(screen.getByRole('combobox', { name: 'Main stream audio bitrate' })).toHaveTextContent(
    '128 kbit/s',
  );
  expect(button('Apply')).toBeEnabled();
});

test('a picture setting typed while another is being applied stays', async () => {
  const { api, answer } = slowServer('setStreamEncoder');
  const user = show(api, <StreamTunePanel owner={{ device: 'gate' }} roles={['main']} />);
  const bitrate = await screen.findByRole('spinbutton', { name: 'Main stream bitrate' });
  await user.clear(bitrate);
  await user.type(bitrate, '2000');
  const apply = screen.getAllByRole('button', { name: 'Apply' })[0] as HTMLElement;
  await user.click(apply);
  await user.clear(bitrate);
  await user.type(bitrate, '3000');
  await answer();
  expect(bitrate).toHaveValue(3000);
  expect(apply).toBeEnabled();
});
