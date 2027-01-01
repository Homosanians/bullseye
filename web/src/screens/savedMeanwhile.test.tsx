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
import { SavedText } from './cases/SavedText';
import { MailServerCard } from './settings/MailServerCard';
import { ModeAutotrackCard } from './settings/ModeAutotrackCard';
import { ModesSection } from './settings/ModesSection';
import { MyEmailRow, usePushDevices, YourDevicesCard } from './settings/NotificationsSection';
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

test('my e-mail address cleared while it is being saved ends up cleared, and never shows what is not stored', async () => {
  const { api, sent, answer } = slowServer('putMyEmail');
  const user = show(api, <MyEmailRow />);
  const field = screen.getByLabelText('E-mail address');
  await user.clear(field);
  await user.type(field, 'me@example.com{Enter}');
  await user.clear(field);
  await user.tab();
  await answer();
  await answer();
  expect(sent).toEqual([['me@example.com'], [null]]);
  expect(field).toHaveValue('');
});

test('the name of my device typed on while it is being saved stays, and goes as the field is left', async () => {
  const { api, sent, answer } = slowServer('renamePushDevice');
  await api.addPushDevice({
    endpoint: 'https://push.example.com/made-up',
    keys: { p256dh: 'k', auth: 'a' },
    label: 'Phone',
  });
  const Mine = () => <YourDevicesCard push={usePushDevices()} />;
  const user = show(api, <Mine />);
  await user.click(await screen.findByRole('button', { name: 'Rename Phone' }));
  const field = screen.getByLabelText('Name of Phone');
  await user.type(field, ' two{Enter}');
  await user.type(field, ' red');
  await answer();
  expect(field).toHaveValue('Phone two red');
  await user.tab();
  await answer();
  expect(sent.map(([, name]) => name)).toEqual(['Phone two', 'Phone two red']);
  // Said once it is stored, and the field is gone.
  expect(await screen.findByText('Phone two red')).toBeInTheDocument();
  expect(screen.queryByRole('textbox')).toBeNull();
});

test('a case text left twice is saved in the order written', async () => {
  const sent: string[] = [];
  const done: (() => void)[] = [];
  const user = show(
    slowServer('updateCase').api,
    <SavedText
      label="Summary"
      kind="area"
      value=""
      onSave={(text) =>
        new Promise((resolve) => {
          sent.push(text);
          done.push(resolve);
        })
      }
    />,
  );
  const field = screen.getByLabelText('Summary');
  await user.type(field, 'One');
  await user.tab();
  await user.type(field, ' two');
  await user.tab();
  // The second waits for the first: the later text is the one that stays stored.
  expect(sent).toEqual(['One']);
  await act(async () => {
    done[0]?.();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(sent).toEqual(['One', 'One two']);
  });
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

test('a picture setting the camera changed is shown as it holds it, and is not sent back', async () => {
  const { api, sent, answerWith } = slowServer('setStreamEncoder');
  const was = (await api.getStreamEncoder({ device: 'gate' }, 'main')).current ?? {};
  const user = show(api, <StreamTunePanel owner={{ device: 'gate' }} roles={['main']} />);
  const bitrate = await screen.findByRole('spinbutton', { name: 'Main stream bitrate' });
  const write = async (value: string) => {
    await user.clear(bitrate);
    await user.type(bitrate, value);
  };
  const apply = screen.getAllByRole('button', { name: 'Apply' })[0] as HTMLElement;
  await write('2000');
  await user.click(apply);
  await write('3000');
  // The camera lowers the keyframe interval by itself.
  const applied = { ...was, bitrateKbps: 2000, govLength: 24 };
  await answerWith({ applied, readBack: applied, differences: [], restartExpected: false });
  await user.click(apply);
  expect(sent.at(-1)?.at(-1)).toEqual({ bitrateKbps: 3000 });
});

test('a sound setting the camera changed is shown as it holds it, and is not sent back', async () => {
  const { api, sent, answerWith } = slowServer('putAudioEncoder');
  const user = show(api, <AudioEncoderCard deviceId="gate" role="main" />);
  await screen.findByRole('combobox', { name: 'Main stream audio sample rate' });
  await chooseOption('Main stream audio sample rate', '48 kHz', user);
  await user.click(button('Apply'));
  await chooseOption('Main stream audio bitrate', '128 kbit/s', user);
  await answerWith({
    applied: { encoding: 'AAC', sampleRateKhz: 16, bitrateKbps: 64 },
    differences: [{ field: 'sampleRateKhz', wanted: '48', actual: '16' }],
  });
  expect(screen.getByRole('combobox', { name: 'Main stream audio sample rate' })).toHaveTextContent(
    '16 kHz',
  );
  await user.click(button('Apply'));
  expect(sent.at(-1)?.at(-1)).toEqual({ bitrateKbps: 128 });
});

/** A camera on G.711 that offers AAC too, its rate changed and not applied as AAC is switched to. */
async function switchToAac(rate: number, aacRates: number[]) {
  const { api, answerWith } = slowServer('putAudioEncoder');
  const user = show(
    {
      ...api,
      getAudioEncoder: () =>
        Promise.resolve({
          role: 'main' as const,
          state: 'on' as const,
          recommendAac: true,
          canTurnOn: false,
          current: { encoding: 'G711' as const, sampleRateKhz: 8, bitrateKbps: 64 },
          options: [
            { encoding: 'G711' as const, sampleRatesKhz: [8, 16, 32], bitratesKbps: [64] },
            { encoding: 'AAC' as const, sampleRatesKhz: aacRates, bitratesKbps: [64] },
          ],
          notes: [],
        }),
    },
    <AudioEncoderCard deviceId="gate" role="main" />,
  );
  await screen.findByRole('combobox', { name: 'Main stream audio sample rate' });
  await chooseOption('Main stream audio sample rate', `${String(rate)} kHz`, user);
  await user.click(button('Switch to AAC'));
  await answerWith({
    applied: { encoding: 'AAC', sampleRateKhz: 8, bitrateKbps: 64 },
    differences: [],
  });
  return screen.getByRole('combobox', { name: 'Main stream audio sample rate' });
}

test('Switch to AAC keeps a sample rate that is not applied yet', async () => {
  expect(await switchToAac(16, [8, 16])).toHaveTextContent('16 kHz');
  expect(button('Apply')).toBeEnabled();
});

test('a sample rate the new encoding does not offer is not kept after Switch to AAC', async () => {
  expect(await switchToAac(32, [8, 16])).toHaveTextContent('8 kHz');
  expect(button('Apply')).toBeDisabled();
});

test('the mail server as the server wrote it is shown, and only what was typed since is unsaved', async () => {
  const { api, sent, answerWith } = slowServer('putMailServer');
  const user = show(api, <MailServerCard />);
  const host = await screen.findByLabelText('Mail host');
  await waitFor(() => {
    expect(host).toBeEnabled();
  });
  await user.type(host, 'Mail.Example');
  const from = screen.getByLabelText('Mail from address');
  await user.type(from, 'bullseye@example.co');
  await user.click(button('Save'));
  await user.type(from, 'm');
  await answerWith({ ...(sent[0]?.[0] as object), host: 'mail.example', configured: true });
  expect(host).toHaveValue('mail.example');
  expect(from).toHaveValue('bullseye@example.com');
  expect(button('Save')).toBeEnabled();
});

test('only the mode chosen since is still to be saved', async () => {
  const { api, sent, answer } = slowServer('saveModeSettings');
  const user = show(api, <ModeAutotrackCard />);
  const of = (mode: string) =>
    screen.findByRole('radiogroup', { name: `Automatic autotrack in ${mode}` });
  await user.click(within(await of('Away')).getByRole('radio', { name: 'On' }));
  await user.click(button('Save'));
  await user.click(within(await of('Home')).getByRole('radio', { name: 'Off' }));
  await answer();
  await user.click(button('Save'));
  // Only the one chosen since is sent.
  expect(sent.slice(1).map(([mode]) => mode)).toEqual(['home']);
});
