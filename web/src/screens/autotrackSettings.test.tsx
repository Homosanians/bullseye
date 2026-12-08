import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, describe, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { PtzResponse } from '../api/types';
import { PANEL_UNDOCKED_QUERY, SETTINGS_CAMERA_UNDOCKED_QUERY } from '../breakpoints';
import { PHONE_QUERY } from '../components/useMediaQuery';
import { autotrackModeChoices } from './settings/autotrackModes';
import { cameraPeopleHref } from './events/eventsAddress';
import { calibrateHref } from './liveAddress';
import { DETECTION } from '../modules/detection/detection';
import { moduleHref } from '../modules/ModuleSettings';
import { Settings } from './Settings';
import { mockBackAtReturn, mockWaitForReturn } from '../api/mockFollow';
import { followRuleOf } from './ptz/followRules';

/*
 * The Autotrack group of a PTZ camera's settings, against the mock box, at desktop width and at 375 px (a phone, where the
 * camera's panel opens over the page). What it still needs links to the fix; Measure response is busy on its button, then shows the
 * figures; Continuous is offered only once the measurement found it.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

// Each test draws a whole camera's Settings panel and saves through the mock box: about 3.5 s
// alone, past 15 s on a loaded machine. The suite's own 30 s (vite.config.ts), not less.
vi.setConfig({ testTimeout: 30_000 });

afterEach(() => {
  window.location.hash = '';
  vi.unstubAllGlobals();
});

/** A window this wide: at 375 px the phone's media query matches. */
function viewport(width: 375 | 1440) {
  vi.stubGlobal('innerWidth', width);
  vi.stubGlobal('matchMedia', (query: string) => ({
    // Below 1230 px the camera's panel opens over the page (`usePanelDocks`), as on a phone.
    matches:
      width === 375 &&
      (query === PHONE_QUERY ||
        query === PANEL_UNDOCKED_QUERY ||
        query === SETTINGS_CAMERA_UNDOCKED_QUERY),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
    addListener: () => undefined,
    removeListener: () => undefined,
  }));
}

/**
 * Where a choice row's control is: in the row on a wide window; on a phone in the row's sheet,
 * opened from its "label … value" row (`SettingRow` `kind="choice"`).
 */
async function choiceControl(
  user: ReturnType<typeof userEvent.setup>,
  group: HTMLElement,
  label: string,
): Promise<HTMLElement> {
  // By the DOM, not by role and name: naming every button of a whole panel is slow in jsdom.
  const summary = Array.from(
    group.querySelectorAll<HTMLElement>('[data-placement="sheet"] [data-setting-summary]'),
  ).find(
    (button) =>
      button.closest('[data-setting-row]')?.querySelector('[id$="-label"]')?.textContent === label,
  );
  if (!summary) return group;
  await user.click(summary);
  return screen.getByRole('dialog', { name: label });
}

/**
 * What a choice row shows: on a phone the value on its summary button (its sheet closed), else the
 * control's own text.
 */
function shownChoice(group: HTMLElement, label: string): string {
  const row = Array.from(group.querySelectorAll<HTMLElement>('[data-setting-row]')).find(
    (one) => one.querySelector('[id$="-label"]')?.textContent === label,
  );
  const summary = row?.querySelector('[data-setting-summary] [id$="-summary"]');
  if (summary) return summary.textContent;
  return within(row ?? group).getByRole('combobox', { name: label }).textContent;
}

/** Closes a phone's choice sheet, if one is open. */
async function closeChoice(user: ReturnType<typeof userEvent.setup>) {
  const done = screen
    .queryAllByRole('dialog')
    .flatMap((dialog) => within(dialog).queryAllByRole('button', { name: 'Done' }));
  for (const button of done) await user.click(button);
}

/** Opens a camera's Settings tab straight from its address, as a link would. */
async function openCamera(
  id: string,
  name: string,
  prepare?: (client: ApiClient) => Promise<void>,
  /** A box of its own: detection off on every camera. */
  detection = true,
) {
  const client = createApiClient({
    fetch: createMockControlPlane(Date.now(), detection ? {} : { detection: false }).fetch,
  });
  await prepare?.(client);
  window.location.hash = `#/settings/cameras/${id}/settings`;
  render(
    <ApiContext value={client}>
      <Routed />
    </ApiContext>,
  );
  // The phone's sheet comes in with a transition that jsdom never ends.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const panel = await screen.findByRole(
    width() === 375 ? 'dialog' : 'complementary',
    { name },
    { timeout: 5_000 },
  );
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  return { user, form, client };
}

const width = () => window.innerWidth;

const autotrackOn = async (client: ApiClient) => {
  await client.updateCameraSettings('yard', { values: { 'autotrack.enabled': true } });
};

describe.each([1440, 375] as const)('at %i px', (px) => {
  test('the group is absent on a camera without PTZ', async () => {
    viewport(px);
    const { form } = await openCamera('gate', 'Gate');
    await within(form).findByRole('region', { name: 'Live view' });
    await act(async () => {
      await Promise.resolve();
    });
    expect(within(form).queryByRole('region', { name: 'Autotrack' })).toBeNull();
    expect(within(form).queryByRole('switch', { name: 'Autotrack' })).toBeNull();
  });

  test('missing prerequisites link to their fix', async () => {
    viewport(px);
    const { user, form } = await openCamera('yard', 'Yard', autotrackOn);
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const fixes = await within(group).findAllByRole('button', {
      name: /Turn on detection|Calibrate click to move|Measure the response/,
    });
    expect(fixes.map((fix) => fix.textContent)).toEqual([
      'Turn on detection',
      'Calibrate click to move',
      'Measure the response',
    ]);

    await user.click(within(group).getByRole('button', { name: 'Measure the response' }));
    expect(within(group).getByRole('button', { name: 'Measure response' })).toHaveFocus();

    await user.click(within(group).getByRole('button', { name: 'Turn on detection' }));
    await waitFor(() => {
      expect(form.querySelector('[data-setting-path="detection.enabled"]')).toContainElement(
        document.activeElement as HTMLElement,
      );
    });

    // Detection switched on in the same panel: its need goes before any save.
    await user.click(within(form).getByRole('switch', { name: 'Object detection' }));
    expect(within(group).queryByRole('button', { name: 'Turn on detection' })).toBeNull();

    // Back as it was, so that leaving the panel asks nothing.
    await user.click(within(form).getByRole('switch', { name: 'Object detection' }));
    await user.click(within(group).getByRole('button', { name: 'Calibrate click to move' }));
    expect(window.location.hash).toBe(calibrateHref('yard'));
  });

  test('measure response shows busy on the button then the figures', async () => {
    viewport(px);
    const first: { response?: PtzResponse } = {};
    const { user, form, client } = await openCamera('yard', 'Yard', async (box) => {
      await autotrackOn(box);
      first.response = await box.measurePtzResponse('yard');
    });
    const measured = first.response;
    if (!measured) throw new Error('not measured');
    let finish: (result: PtzResponse) => void = () => undefined;
    vi.spyOn(client, 'measurePtzResponse').mockReturnValue(
      new Promise<PtzResponse>((resolve) => {
        finish = resolve;
      }),
    );
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const measure = within(group).getByRole('button', { name: 'Measure again' });
    await user.click(measure);
    await user.click(await screen.findByRole('button', { name: 'Start' }));
    // The dialog closes on Start; past the busy delay the button itself is busy; no line says it runs.
    fireEvent(measure, new Event('webkitAnimationEnd', { bubbles: true }));
    expect(measure).toHaveAttribute('aria-busy', 'true');
    expect(within(group).queryByText(/Measuring/)).toBeNull();

    await act(async () => {
      finish({ ...measured, stepTimeMs: 1200 });
      await Promise.resolve();
    });
    await waitFor(() => {
      expect(measure).not.toHaveAttribute('aria-busy');
    });
    const figures = within(group).getByText('Step time').closest('div');
    expect(figures).toHaveTextContent('1.2 s');
    expect(within(group).getByText('Delay before a step').closest('div')).toHaveTextContent(
      '0.6 s',
    );
  });

  test('measure response asks first: Cancel sends nothing, Start sends it once', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', autotrackOn);
    const sent = vi.spyOn(client, 'measurePtzResponse');
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const measure = within(group).getByRole('button', { name: 'Measure response' });

    await user.click(measure);
    const confirm = await screen.findByRole('dialog', { name: 'Measure response' });
    expect(confirm).toHaveTextContent(
      'The camera moves and zooms for about a minute. Everyone watching it sees it move, and its recording follows it.',
    );
    // Cancel is first and takes the focus, so Enter right after opening does not move the camera.
    expect(within(confirm).getByRole('button', { name: 'Cancel' })).toHaveFocus();
    expect(sent).not.toHaveBeenCalled();

    await user.click(within(confirm).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog', { name: 'Measure response' })).toBeNull();
    });
    expect(sent).not.toHaveBeenCalled();
    expect(measure).not.toHaveAttribute('aria-busy');

    await user.click(measure);
    const again = await screen.findByRole('dialog', { name: 'Measure response' });
    await user.click(within(again).getByRole('button', { name: 'Start' }));
    // The dialog closes on Start; the button carries the wait.
    expect(screen.queryByRole('dialog', { name: 'Measure response' })).toBeNull();
    expect(sent).toHaveBeenCalledTimes(1);
    expect(sent).toHaveBeenCalledWith('yard');
    await within(group).findByText('Step time');
    expect(sent).toHaveBeenCalledTimes(1);
  });

  test('a camera pinned to the global value follows it again once its row is touched back and saved', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', async (api) => {
      await autotrackOn(api);
      await api.updateCameraSettings('yard', { values: { 'autotrack.move_mode': 'auto' } });
    });
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const modes = within(await choiceControl(user, group, 'How it moves')).getByRole('radiogroup', {
      name: 'How it moves',
    });
    await user.click(within(modes).getByRole('radio', { name: 'Steps' }));
    await user.click(within(modes).getByRole('radio', { name: 'Auto' }));
    await closeChoice(user);
    expect(
      within(group).getByText('Follows the global setting again when saved.'),
    ).toBeInTheDocument();
    // The camera's Save is the one this change enables (the page behind has its own).
    const save = screen
      .getAllByRole('button', { name: 'Save' })
      .find((button) => !(button as HTMLButtonElement).disabled);
    expect(save).toBeDefined();
    await user.click(save as HTMLElement);
    await waitFor(async () => {
      // A camera-only setting: no own value left, so the built-in default holds.
      const mode = (await client.getCameraSettings('yard')).values.find(
        (value) => value.path === 'autotrack.move_mode',
      );
      expect(mode?.source).not.toBe('camera');
    });
  });

  test('typing the global value into a duration keeps the unit and the text being typed', async () => {
    viewport(px);
    const { user, form } = await openCamera('yard', 'Yard', autotrackOn);
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const longest = await choiceControl(user, group, 'Longest follow');
    const field = within(longest).getByRole('spinbutton', { name: 'Longest follow' });
    const unit = within(longest).getByRole('combobox', { name: 'Longest follow unit' });
    await user.click(unit);
    await user.click(screen.getByRole('option', { name: 'sec' }));
    await user.clear(field);
    // 300 s is the global value: no override, but the field keeps seconds and what is typed.
    await user.type(field, '300');
    expect(field).toHaveValue(300);
    expect(unit).toHaveTextContent('sec');
    expect(
      within(group).queryByRole('button', { name: /Use the global value for Longest follow/ }),
    ).toBeNull();
    await user.type(field, '0');
    expect(field).toHaveValue(3000);
    expect(
      within(group).getByRole('button', { name: /Use the global value for Longest follow/ }),
    ).toBeInTheDocument();
  });

  test('continuous is not offered without a measurement', async () => {
    viewport(px);
    const { user, form } = await openCamera('yard', 'Yard', async (client) => {
      await autotrackOn(client);
      // Calibrated, so a measurement can work out the speeds of continuous moves.
      await client.updateCameraSettings('yard', {
        values: { 'ptz.view_pan_share': 0.25, 'ptz.view_tilt_share': 0.15 },
      });
    });
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const modes = within(await choiceControl(user, group, 'How it moves')).getByRole('radiogroup', {
      name: 'How it moves',
    });
    expect(
      within(modes)
        .getAllByRole('radio')
        .map((radio) => radio.getAttribute('value')),
    ).toEqual(['auto', 'steps']);
    expect(within(group).queryByText('Step time')).toBeNull();

    await user.click(within(group).getByRole('button', { name: 'Measure response' }));
    await user.click(await screen.findByRole('button', { name: 'Start' }));
    await within(group).findByText('Step time');
    // Three ways now: on a phone the choice is a row of its own whose sheet holds them.
    const measured = within(await choiceControl(user, group, 'How it moves')).getByRole(
      'radiogroup',
      { name: 'How it moves' },
    );
    expect(within(measured).getByRole('radio', { name: 'Continuous' })).toBeEnabled();
    await closeChoice(user);
    expect(within(group).getByRole('button', { name: 'Measure again' })).toBeInTheDocument();
    // Measured: that need is met.
    expect(within(group).queryByRole('button', { name: 'Measure the response' })).toBeNull();
  });

  test('zoom to keep the size is a switch, off by default, only on a camera that can zoom', async () => {
    viewport(px);
    const { form } = await openCamera('yard', 'Yard', autotrackOn);
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    expect(within(group).getByRole('switch', { name: 'Zoom to keep the size' })).not.toBeChecked();
    cleanup();

    // The same camera, as a box says it cannot zoom for a follow: no switch that would do nothing there.
    const mock = createMockControlPlane(Date.now());
    const client = createApiClient({
      fetch: async (input, init) => {
        const response = await mock.fetch(input, init);
        if (!input.endsWith('/ptz/capabilities')) return response;
        const body = (await response.json()) as { offer: Record<string, unknown> };
        return new Response(
          JSON.stringify({ ...body, offer: { ...body.offer, followZoom: false } }),
          {
            status: response.status,
            headers: { 'content-type': 'application/json' },
          },
        );
      },
    });
    await autotrackOn(client);
    window.location.hash = '#/settings/cameras/yard/settings';
    render(
      <ApiContext value={client}>
        <Routed />
      </ApiContext>,
    );
    const panel = await screen.findByRole(
      width() === 375 ? 'dialog' : 'complementary',
      { name: 'Yard' },
      { timeout: 5_000 },
    );
    const plain = await within(panel).findByRole('region', { name: 'Autotrack' });
    await within(plain).findByRole('switch', { name: 'Autotrack' });
    expect(within(plain).queryByRole('switch', { name: 'Zoom to keep the size' })).toBeNull();
  });

  test('people first is a switch, on by default, that a camera can switch off for itself', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', autotrackOn);
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const people = within(group).getByRole('switch', { name: 'People first' });
    expect(people).toBeChecked();

    await user.click(people);
    const save = screen
      .getAllByRole('button', { name: 'Save' })
      .find((button) => !(button as HTMLButtonElement).disabled);
    expect(save).toBeDefined();
    await user.click(save as HTMLElement);
    await waitFor(async () => {
      const own = (await client.getCameraSettings('yard')).values.find(
        (value) => value.path === 'autotrack.prefer_people',
      );
      expect(own).toMatchObject({ source: 'camera', value: false });
    });
  });

  test('aim at offers head and body, box centre and box edges; a camera takes the global value until it sets its own', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', async (api) => {
      await autotrackOn(api);
      await api.updateSettings({ values: { 'autotrack.aim': 'centre' } });
    });
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    const aim = within(await choiceControl(user, group, 'Aim at')).getByRole('radiogroup', {
      name: 'Aim at',
    });
    expect(
      within(aim)
        .getAllByRole('radio')
        .map((radio) => radio.closest('label')?.textContent),
    ).toEqual(['Head and body', 'Box centre', 'Box edges']);
    // The global value holds on the camera, with its hint under the choices.
    expect(within(aim).getByRole('radio', { name: 'Box centre' })).toBeChecked();
    expect(
      within(group).getByText('Keeps the middle of the detected box in the middle of the picture.'),
    ).toBeInTheDocument();

    await user.click(within(aim).getByRole('radio', { name: 'Box edges' }));
    expect(
      within(group).getByText(
        'Moves only when the box nears the edge of the picture, and just enough to keep it in.',
      ),
    ).toBeInTheDocument();
    await closeChoice(user);
    const save = screen
      .getAllByRole('button', { name: 'Save' })
      .find((button) => !(button as HTMLButtonElement).disabled);
    expect(save).toBeDefined();
    await user.click(save as HTMLElement);
    await waitFor(async () => {
      const own = (await client.getCameraSettings('yard')).values.find(
        (value) => value.path === 'autotrack.aim',
      );
      expect(own).toMatchObject({ source: 'camera', value: 'edges' });
    });
    const global = (await client.getSettings()).values.find(
      (value) => value.path === 'autotrack.aim',
    );
    expect(global?.value).toBe('centre');
  });

  test('no sideways scroll at 375 px: the rows wrap, nothing is set wider than the panel', async () => {
    viewport(px);
    const { user, form } = await openCamera('yard', 'Yard', autotrackOn);
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    await user.click(within(group).getByRole('button', { name: 'Measure response' }));
    await user.click(await screen.findByRole('button', { name: 'Start' }));
    await within(group).findByText('Step time');
    await user.click(within(group).getByRole('button', { name: 'Advanced' }));
    await within(group).findByRole('spinbutton', { name: 'Dead zone' });
    // jsdom lays nothing out: what can make a phone scroll sideways is a width written on an element; the group writes none.
    const fixed = Array.from(group.querySelectorAll<HTMLElement>('[style]')).filter((element) =>
      /(^|;)\s*(min-)?width\s*:/.test(element.getAttribute('style') ?? ''),
    );
    expect(fixed).toEqual([]);
    // The figures are a list of label and value, which wraps; never a table.
    expect(within(group).queryByRole('table')).toBeNull();
  });
});

/** A public filter of the yard's people: one a camera's follows may start from. */
const yardPeople = async (client: ApiClient) => {
  await client.createFilter({
    name: 'Yard people',
    visibility: 'public',
    conditions: {
      version: 1,
      all: [
        { kind: 'camera', include: ['yard'], leaveOut: [] },
        { kind: 'label', include: ['person'], leaveOut: [] },
      ],
    },
  });
};

describe.each([1440, 375] as const)('follow automatically at %i px', (px) => {
  test('a filter that covers the camera starts its follows: the rule is written on the filter at once, and Off takes it away', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', async (box) => {
      await box.updateCameraSettings('yard', {
        values: { 'autotrack.enabled': true, 'detection.enabled': true },
      });
      await yardPeople(box);
    });
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    await waitFor(() => {
      expect(group.querySelector('[data-setting-row="label:Follow automatically"]')).not.toBeNull();
    });
    const pickerIn = async () =>
      within(await choiceControl(user, group, 'Follow automatically')).getByRole('combobox', {
        name: 'Follow automatically',
      });
    expect(shownChoice(group, 'Follow automatically')).toBe('Off');
    const before = await client.getCameraFollowRule('yard');
    const mine = before.filters.find((choice) => choice.name === 'Yard people');
    expect(mine).toBeDefined();
    // A built-in is never offered: its rules card is not drawn, so the rule could not be seen on it.
    expect(before.filters.map((choice) => choice.name)).not.toContain('Detections');

    await user.click(await pickerIn());
    await user.click(await screen.findByRole('option', { name: 'Yard people' }));
    await waitFor(() => {
      expect(shownChoice(group, 'Follow automatically')).toBe('Yard people');
    });
    // Saved at once, so a phone's sheet closes on its success.
    expect(screen.queryByRole('dialog', { name: 'Follow automatically' })).toBeNull();
    // One source of truth: the same rule, on the filter.
    const [rule] = await client.listFilterRules(mine?.filterId ?? '');
    expect(rule).toMatchObject({ kind: 'ptz_autotrack', params: { camera_id: 'yard' } });
    // Saved at once: the settings' Save bar has nothing to save.
    expect(within(form).queryByRole('button', { name: 'Discard' })).toBeNull();

    await user.click(await pickerIn());
    await user.click(await screen.findByRole('option', { name: 'Off' }));
    await waitFor(async () => {
      expect(await client.listFilterRules(mine?.filterId ?? '')).toEqual([]);
    });
  });

  test('Everything comes after Off, a hairline before the filters; it takes the filter rule place and the card still saves', async () => {
    viewport(px);
    const { user, form, client } = await openCamera('yard', 'Yard', async (box) => {
      await box.updateCameraSettings('yard', {
        values: { 'autotrack.enabled': true, 'detection.enabled': true },
      });
      await yardPeople(box);
      const yard = (await box.getCameraFollowRule('yard')).filters.find(
        (choice) => choice.name === 'Yard people',
      );
      await box.setCameraFollowRule('yard', { filterId: yard?.filterId ?? null });
    });
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    await waitFor(() => {
      expect(group.querySelector('[data-setting-row="label:Follow automatically"]')).not.toBeNull();
    });
    const pickerIn = async () =>
      within(await choiceControl(user, group, 'Follow automatically')).getByRole('combobox', {
        name: 'Follow automatically',
      });
    let picker = await pickerIn();
    await waitFor(() => {
      expect(picker).toHaveTextContent('Yard people');
    });

    // Off and Everything, then the filters in a group of their own (the hairline between).
    await user.click(picker);
    const list = await screen.findByRole('listbox');
    const groups = within(list).getAllByRole('group');
    expect(groups).toHaveLength(2);
    expect(
      within(groups[0] as HTMLElement)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['Off', 'Everything']);
    expect(
      within(groups[1] as HTMLElement).getByRole('option', { name: 'Yard people' }),
    ).toBeInTheDocument();
    await user.keyboard('{Escape}');
    // Escape closes the list only; the sheet around it (a phone's) stays.
    expect(picker).toBeInTheDocument();
    await closeChoice(user);

    // A row of the card edited first, then Everything chosen: saved at once, the filter's rule gone, the edit kept.
    const modes = within(await choiceControl(user, group, 'How it moves')).getByRole('radiogroup', {
      name: 'How it moves',
    });
    await user.click(within(modes).getByRole('radio', { name: 'Steps' }));
    await closeChoice(user);
    picker = await pickerIn();
    await user.click(picker);
    await user.click(await screen.findByRole('option', { name: 'Everything' }));
    await waitFor(() => {
      expect(shownChoice(group, 'Follow automatically')).toBe('Everything');
    });
    expect((await client.getCameraFollowRule('yard')).everything).toBe(true);
    // What was saved is what Live's auto-follow status says, beside the picture this panel opens over.
    expect(followRuleOf('yard')?.everything).toBe(true);
    const yard = (await client.getCameraFollowRule('yard')).filters.find(
      (choice) => choice.name === 'Yard people',
    );
    expect(await client.listFilterRules(yard?.filterId ?? '')).toEqual([]);
    await closeChoice(user);
    expect(
      within(
        within(await choiceControl(user, group, 'How it moves')).getByRole('radiogroup', {
          name: 'How it moves',
        }),
      ).getByRole('radio', { name: 'Steps' }),
    ).toBeChecked();
    await closeChoice(user);

    // The card's own Save goes on from the camera settings' new revision: no "changed meanwhile".
    const save = screen
      .getAllByRole('button', { name: 'Save' })
      .find((button) => !(button as HTMLButtonElement).disabled);
    await user.click(save as HTMLElement);
    await waitFor(async () => {
      const values = (await client.getCameraSettings('yard')).values;
      expect(values.find((value) => value.path === 'autotrack.move_mode')?.value).toBe('steps');
    });
    expect(screen.queryByText('The settings were changed meanwhile', { exact: false })).toBeNull();
    expect(
      (await client.getCameraSettings('yard')).values.find(
        (value) => value.path === 'autotrack.follow_everything',
      )?.value,
    ).toBe(true);
  });
});

test('a camera that may not follow is refused on the Follow automatically picker in plain words', async () => {
  viewport(1440);
  const { user, form } = await openCamera('yard', 'Yard', async (box) => {
    await autotrackOn(box);
    await yardPeople(box);
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  const picker = await within(group).findByRole('combobox', { name: 'Follow automatically' });
  await user.click(picker);
  await user.click(await screen.findByRole('option', { name: 'Yard people' }));
  await waitFor(() => {
    expect(picker).toHaveAccessibleDescription(/Detection is off for Yard/);
  });
  expect(picker).toHaveTextContent('Off');
});

test('a filter edited so that it leaves the camera out says so on Follow automatically, with the way to make one', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (box) => {
    await box.updateCameraSettings('yard', {
      values: { 'autotrack.enabled': true, 'detection.enabled': true },
    });
    await yardPeople(box);
    const made = (await box.getCameraFollowRule('yard')).filters.find(
      (choice) => choice.name === 'Yard people',
    );
    await box.setCameraFollowRule('yard', { filterId: made?.filterId ?? null });
    await box.updateFilter(made?.filterId ?? '', {
      name: 'Yard people',
      conditions: { version: 1, all: [{ kind: 'camera', include: ['gate'], leaveOut: [] }] },
    });
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  expect(
    await within(group).findByText(
      /Yard people no longer covers this camera, so it starts nothing here/,
    ),
  ).toBeInTheDocument();
  expect(
    within(group).getByRole('button', { name: 'Make a filter for this camera' }),
  ).toBeInTheDocument();
});

test('while the rule waits for the camera to come back, Make a filter for this camera is still under the picker', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (box) => {
    await box.updateCameraSettings('yard', {
      values: { 'autotrack.enabled': true, 'detection.enabled': true },
    });
    await yardPeople(box);
    const made = (await box.getCameraFollowRule('yard')).filters.find(
      (choice) => choice.name === 'Yard people',
    );
    await box.setCameraFollowRule('yard', { filterId: made?.filterId ?? null });
    mockWaitForReturn('yard');
  });
  try {
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    expect(await within(group).findByText(/The camera is not back yet/)).toBeInTheDocument();
    expect(
      within(group).getByRole('button', { name: 'Make a filter for this camera' }),
    ).toBeInTheDocument();
  } finally {
    mockBackAtReturn('yard');
  }
});

test('Make a filter for this camera opens the search of its people, to save as a filter', async () => {
  viewport(1440);
  const { user, form } = await openCamera('yard', 'Yard', autotrackOn);
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  await user.click(
    await within(group).findByRole('button', { name: 'Make a filter for this camera' }),
  );
  expect(window.location.hash).toBe(cameraPeopleHref('yard'));
  expect(window.location.hash).toContain('camera=yard');
});

test('a camera that does not report where it points is not offered the measurement or its need', async () => {
  viewport(1440);
  const { form } = await openCamera('orchard', 'Orchard', async (client) => {
    await client.testPtz('orchard', true);
    await client.updateCameraSettings('orchard', { values: { 'autotrack.enabled': true } });
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  expect(within(group).queryByRole('button', { name: /Measure/ })).toBeNull();
  expect(within(group).queryByRole('button', { name: 'Measure the response' })).toBeNull();
  // Orchard detects already (the mock box's last camera): nothing is left to do.
  expect(within(group).queryByText(/left to do/)).toBeNull();
});

test('a camera nothing turns says so as the one need, with no fix; a camera turned in short turns says it follows more roughly', async () => {
  viewport(1440);
  const fixed = await openCamera('dune', 'Dune', async (client) => {
    await client.updateCameraSettings('dune', {
      values: { 'autotrack.enabled': true, 'detection.enabled': false },
    });
  });
  const group = await within(fixed.form).findByRole('region', { name: 'Autotrack' });
  expect(
    await within(group).findByText("This camera can't turn, so it can't follow."),
  ).toBeTruthy();
  // Not the switch's usual needs, and nothing to press.
  expect(within(group).queryByText(/left to do/)).toBeNull();
  expect(within(group).queryByRole('button', { name: 'Turn on detection' })).toBeNull();
  cleanup();

  const pulsed = await openCamera('gantry', 'Gantry', async (client) => {
    await client.updateCameraSettings('gantry', { values: { 'autotrack.enabled': true } });
  });
  const rough = await within(pulsed.form).findByRole('region', { name: 'Autotrack' });
  expect(await within(rough).findByText(/Following is rougher on this camera/)).toBeTruthy();
  expect(within(rough).queryByText(/can't turn/)).toBeNull();
});

test('with detection off on every camera, Turn on detection goes to Settings › Modules', async () => {
  viewport(1440);
  const { user, form } = await openCamera('yard', 'Yard', autotrackOn, false);
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  // Detection's rows are not drawn: no focus request is left waiting for them.
  expect(form.querySelector('[data-setting-path="detection.enabled"]')).toBeNull();
  await user.click(await within(group).findByRole('button', { name: 'Turn on detection' }));
  expect(window.location.hash).toBe(moduleHref(DETECTION));
});

test('speeds measured before the calibration say so, with what is missing, and the calibration is a need even without Absolute', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (client) => {
    await autotrackOn(client);
    await client.measurePtzResponse('yard');
    // A camera with no Absolute moves: only the measurement asks for the calibration.
    const real = client.getPtzCapabilities.bind(client);
    vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => ({
      ...(await real(id)),
      moveModes: ['fov'],
    }));
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  await within(group).findByText('Step time');
  expect(within(group).getByText('Left and right').closest('div')).toHaveTextContent(
    'Measured, needs calibration',
  );
  expect(within(group).getByText('Up and down').closest('div')).toHaveTextContent(
    'Measured, needs calibration',
  );
  expect(within(group).getByText(/Calibrate the view in this camera's PTZ settings/)).toBeVisible();
  expect(
    within(group).getByRole('button', { name: 'Calibrate click to move' }),
  ).toBeInTheDocument();
});

test('the zoom curve is one line: how far the zoom narrows the picture, or not measured with the reason', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (client) => {
    await autotrackOn(client);
    await client.measurePtzResponse('yard');
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  await within(group).findByText('Step time');
  expect(within(group).getByText('Zoom').closest('div')).toHaveTextContent(
    'Narrows the picture up to 8.2 times',
  );
  cleanup();

  const reason =
    "The camera's live picture was not available (detection is not running on it), so how much its zoom narrows the picture was not measured.";
  const { form: unmeasured } = await openCamera('yard', 'Yard', async (client) => {
    await autotrackOn(client);
    await client.measurePtzResponse('yard');
    const real = client.getPtzCapabilities.bind(client);
    vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
      const caps = await real(id);
      return caps.response
        ? {
            ...caps,
            response: { ...caps.response, zoomNarrowsUpTo: null, missing: { zoomCurve: reason } },
          }
        : caps;
    });
  });
  const again = await within(unmeasured).findByRole('region', { name: 'Autotrack' });
  await within(again).findByText('Step time');
  expect(within(again).getByText('Zoom').closest('div')).toHaveTextContent('Not measured');
  expect(within(again).getByText(reason)).toBeVisible();
  expect(again).not.toHaveTextContent('·');
});

describe('Return to (autotrack.return_preset)', () => {
  /** The camera's Return to select in its Autotrack card. */
  async function returnPicker(form: HTMLElement) {
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    return within(group).findByRole('combobox', { name: 'Return to' });
  }

  /** The camera's Save: the one an edit enables (the page behind has its own). */
  async function save(user: ReturnType<typeof userEvent.setup>) {
    const button = screen
      .getAllByRole('button', { name: 'Save' })
      .find((candidate) => !(candidate as HTMLButtonElement).disabled);
    expect(button).toBeDefined();
    await user.click(button as HTMLElement);
  }

  const returnValue = async (client: ApiClient) =>
    (await client.getCameraSettings('yard')).values.find(
      (value) => value.path === 'autotrack.return_preset',
    );

  test('is Home by default, then the camera presets by name', async () => {
    viewport(1440);
    const { user, form } = await openCamera('yard', 'Yard');
    const picker = await returnPicker(form);
    expect(picker).toHaveTextContent('Home');
    expect(picker).not.toBeDisabled();
    await user.click(picker);
    await screen.findByRole('option', { name: 'Door' });
    const names = screen.getAllByRole('option').map((option) => option.textContent);
    expect(names[0]).toBe('Home');
    expect(names.join(' ')).not.toContain('·');
  });

  test('choosing a preset writes its key on Save', async () => {
    viewport(1440);
    const { user, form, client } = await openCamera('yard', 'Yard');
    const picker = await returnPicker(form);
    await user.click(picker);
    await user.click(await screen.findByRole('option', { name: 'Door' }));
    expect(picker).toHaveTextContent('Door');
    await save(user);
    await waitFor(async () => {
      const own = await returnValue(client);
      expect(own?.source).toBe('camera');
      expect(own?.value).toBe('slot:1');
    });
  });

  test('Home clears the setting on Save', async () => {
    viewport(1440);
    const { user, form, client } = await openCamera('yard', 'Yard', async (api) => {
      await api.updateCameraSettings('yard', { values: { 'autotrack.return_preset': 'slot:1' } });
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toHaveTextContent('Door');
    });
    await user.click(picker);
    await user.click(await screen.findByRole('option', { name: 'Home' }));
    expect(picker).toHaveTextContent('Home');
    await save(user);
    await waitFor(async () => {
      const own = await returnValue(client);
      expect(own?.source).not.toBe('camera');
      expect(own?.value ?? null).toBeNull();
    });
  });

  test('a camera with no working home and no presets shows it disabled, with why', async () => {
    viewport(1440);
    const { form } = await openCamera('yard', 'Yard', (client) => {
      const real = client.getPtzCapabilities.bind(client);
      vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
        const caps = await real(id);
        return {
          ...caps,
          homeWorks: false,
          home: { supported: false, settable: false },
          offer: {
            ...caps.offer,
            presets: false,
            savePreset: false,
            goHome: false,
            setHome: false,
          },
        };
      });
      return Promise.resolve();
    });
    const picker = await returnPicker(form);
    expect(picker).toBeDisabled();
    expect(picker).toHaveTextContent('Home');
    expect(picker).toHaveAccessibleDescription(/This camera can't keep a home or presets/);
  });

  test('a camera that can keep a home or presets but has none set yet says where to set them', async () => {
    viewport(1440);
    const { form } = await openCamera('yard', 'Yard', (client) => {
      const real = client.getPtzCapabilities.bind(client);
      vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
        const caps = await real(id);
        return {
          ...caps,
          homeWorks: false,
          home: { supported: false, settable: true },
          offer: { ...caps.offer, presets: true, savePreset: true, goHome: false, setHome: true },
        };
      });
      const list = client.listPtzPresets.bind(client);
      vi.spyOn(client, 'listPtzPresets').mockImplementation(async (id) => ({
        ...(await list(id)),
        presets: [],
      }));
      return Promise.resolve();
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toBeDisabled();
    });
    expect(picker).toHaveTextContent('Home');
    expect(picker).toHaveAccessibleDescription(
      /Nothing to return to: set a home or presets in the Presets panel on Live./,
    );
    expect(picker).not.toHaveAccessibleDescription(/can't keep/);
  });

  test('a saved key on a camera that lists no presets is Missing preset', async () => {
    viewport(1440);
    const { form } = await openCamera('yard', 'Yard', async (client) => {
      await client.updateCameraSettings('yard', {
        values: { 'autotrack.return_preset': 'slot:9' },
      });
      const real = client.getPtzCapabilities.bind(client);
      vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
        const caps = await real(id);
        return { ...caps, offer: { ...caps.offer, presets: false } };
      });
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toHaveTextContent('Missing preset');
    });
    expect(picker).not.toHaveTextContent('slot:9');
    expect(picker).not.toBeDisabled();
  });

  test('Save with Return to untouched keeps the missing preset', async () => {
    viewport(1440);
    const { user, form, client } = await openCamera('yard', 'Yard', async (api) => {
      await api.updateCameraSettings('yard', { values: { 'autotrack.return_preset': 'slot:9' } });
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toHaveTextContent('Missing preset');
    });
    // Another row of the card changes; Return to is left as it is.
    const group = await within(form).findByRole('region', { name: 'Autotrack' });
    await user.click(within(group).getByRole('switch', { name: 'Autotrack' }));
    await save(user);
    await waitFor(async () => {
      const enabled = (await client.getCameraSettings('yard')).values.find(
        (value) => value.path === 'autotrack.enabled',
      );
      expect(enabled?.source).toBe('camera');
    });
    const own = await returnValue(client);
    expect(own?.source).toBe('camera');
    expect(own?.value).toBe('slot:9');
  });

  test('a camera with no working home but with presets keeps it enabled', async () => {
    viewport(1440);
    const { form } = await openCamera('yard', 'Yard', (client) => {
      const real = client.getPtzCapabilities.bind(client);
      vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => ({
        ...(await real(id)),
        homeWorks: false,
        home: { supported: false, settable: false },
      }));
      return Promise.resolve();
    });
    const picker = await returnPicker(form);
    await act(async () => {
      await Promise.resolve();
    });
    expect(picker).not.toBeDisabled();
  });

  test('a saved preset that is gone shows as Missing preset and stays chosen until changed', async () => {
    viewport(1440);
    const { user, form, client } = await openCamera('yard', 'Yard', async (api) => {
      await api.updateCameraSettings('yard', { values: { 'autotrack.return_preset': 'slot:9' } });
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toHaveTextContent('Missing preset');
    });
    expect(picker).toHaveAccessibleDescription(/goes home/);
    // Nothing was changed: the key stays as it is.
    expect((await returnValue(client))?.value).toBe('slot:9');
    await user.click(picker);
    await user.click(await screen.findByRole('option', { name: 'Door' }));
    expect(picker).toHaveTextContent('Door');
  });

  test('a listed preset the camera lost is Missing preset too, and not offered otherwise', async () => {
    viewport(1440);
    const { user, form } = await openCamera('yard', 'Yard', async (client) => {
      await client.updateCameraSettings('yard', {
        values: { 'autotrack.return_preset': 'slot:1' },
      });
      const real = client.listPtzPresets.bind(client);
      vi.spyOn(client, 'listPtzPresets').mockImplementation(async (id) => {
        const answer = await real(id);
        return {
          ...answer,
          presets: answer.presets.map((preset) =>
            preset.key === 'slot:1' ? { ...preset, missing: true } : preset,
          ),
        };
      });
    });
    const picker = await returnPicker(form);
    await waitFor(() => {
      expect(picker).toHaveTextContent('Missing preset');
    });
    await user.click(picker);
    await screen.findByRole('option', { name: 'Home' });
    expect(screen.queryByRole('option', { name: 'Door' })).toBeNull();
  });

  test('a saved return preset shows its key while the presets are not known', async () => {
    viewport(1440);
    const { form } = await openCamera('yard', 'Yard', async (client) => {
      await client.updateCameraSettings('yard', {
        values: { 'autotrack.return_preset': 'slot:9' },
      });
      vi.spyOn(client, 'listPtzPresets').mockRejectedValue(new Error('no answer'));
    });
    const picker = await returnPicker(form);
    await act(async () => {
      await Promise.resolve();
    });
    expect(picker).toHaveTextContent('slot:9');
    expect(picker).not.toHaveTextContent('Missing');
  });
});

describe('autotrackModeChoices', () => {
  const measured: PtzResponse = {
    measuredAt: '2026-11-14T10:00:00Z',
    stepDelayMs: 600,
    stepTimeMs: 700,
    continuousDelayMs: 550,
    panSpeeds: [{ velocity: 1, imageSpeed: 1 }],
    tiltSpeeds: [],
    panContinuous: true,
    tiltContinuous: false,
    missing: {},
  };
  const words = {
    auto: 'Auto',
    steps: 'Steps',
    continuous: 'Continuous',
    notMeasured: (mode: string) => `${mode} (not measured)`,
  };
  const values = (choices: readonly { value: string; disabled?: boolean }[]) =>
    choices.filter((choice) => choice.disabled !== true).map((choice) => choice.value);

  test('Continuous is offered once continuous moves were measured on one axis or both', () => {
    expect(values(autotrackModeChoices(null, 'auto', words))).toEqual(['auto', 'steps']);
    expect(values(autotrackModeChoices(measured, 'auto', words))).toEqual([
      'auto',
      'steps',
      'continuous',
    ]);
    expect(
      values(autotrackModeChoices({ ...measured, panContinuous: false }, 'auto', words)),
    ).toEqual(['auto', 'steps']);
  });

  test('a saved Continuous the camera lacks stays shown, marked and not choosable', () => {
    expect(autotrackModeChoices(undefined, 'continuous', words).at(-1)).toEqual({
      value: 'continuous',
      label: 'Continuous (not measured)',
      disabled: true,
    });
  });
});

test('the global Autotrack card has aim at, head and body by default', async () => {
  window.location.hash = '#/settings/cameras';
  const client = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  render(
    <ApiContext value={client}>
      <Routed />
    </ApiContext>,
  );
  const card = await screen.findByRole('region', { name: 'Autotrack' }, { timeout: 5_000 });
  const aim = within(card).getByRole('radiogroup', { name: 'Aim at' });
  expect(within(aim).getAllByRole('radio')).toHaveLength(3);
  expect(within(aim).getByRole('radio', { name: 'Head and body' })).toBeChecked();
  expect(
    within(card).getByText(
      "Keeps a person's head and upper body in the middle, and the middle of a vehicle.",
    ),
  ).toBeInTheDocument();
});

test('a camera with no way home has one line for autotrack and for its home, no switch, and keeps its idle time', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (client) => {
    // An on left by the old experimental autotrack, for the camera itself: it counts for nothing now.
    await client.updateCameraSettings('yard', { values: { 'autotrack.enabled': true } });
    const real = client.getPtzCapabilities.bind(client);
    vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => ({
      ...(await real(id)),
      noWayHome: true,
    }));
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });

  expect(
    within(group).getByText("Can't follow: Bullseye has no home for this camera."),
  ).toBeVisible();
  expect(within(group).queryByRole('switch')).toBeNull();
  expect(within(group).queryByText('Experimental')).toBeNull();
  expect(
    within(form).getByText(/Set where it goes home, and when, in the camera's own app\./),
  ).toBeVisible();
  // The idle time stays: after it Bullseye counts the camera home, and its own return should match.
  const idle = within(form).getByRole('spinbutton', { name: 'Return home after idle' });
  expect(idle).toBeVisible();
  expect(form).toHaveTextContent(/set the same time as the camera’s own return/);
  expect(form).not.toHaveTextContent('·');
});

/** Yard with no way home, its idle time as given (the mock's default is 0, never). */
async function openNoWayHome(returnHomeAfter: number | null) {
  return openCamera('yard', 'Yard', async (client) => {
    if (returnHomeAfter !== null) {
      await client.updateCameraSettings('yard', {
        values: { 'ptz.return_home_after': returnHomeAfter },
      });
    }
    const real = client.getPtzCapabilities.bind(client);
    vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => ({
      ...(await real(id)),
      noWayHome: true,
    }));
  });
}

const NO_IDLE_TIME =
  /Set Return home after idle to the camera’s own return time\. At 0 Bullseye counts it home only after 5 minutes with no move, and its zones stay paused until then\./;

test('a camera with no way home and no idle time warns on its PTZ card', async () => {
  viewport(1440);
  const { form } = await openNoWayHome(null);
  const ptz = await within(form).findByRole('region', { name: 'PTZ' });

  expect(await within(ptz).findByText(NO_IDLE_TIME)).toBeVisible();
  expect(form).not.toHaveTextContent('·');
});

test('a camera with no way home and its idle time set has no warning', async () => {
  viewport(1440);
  const { form } = await openNoWayHome(120);
  const ptz = await within(form).findByRole('region', { name: 'PTZ' });
  await within(ptz).findByRole('spinbutton', { name: 'Return home after idle' });

  expect(within(ptz).queryByText(NO_IDLE_TIME)).toBeNull();
});

test('a camera that can find its way home keeps the on it takes from all cameras', async () => {
  viewport(1440);
  const { form } = await openCamera('yard', 'Yard', async (client) => {
    await client.updateSettings({ values: { 'autotrack.enabled': true } });
  });
  const group = await within(form).findByRole('region', { name: 'Autotrack' });
  const toggle = await within(group).findByRole('switch', { name: 'Autotrack' });

  expect(toggle).toBeChecked();
  expect(within(group).queryByText('Experimental')).toBeNull();
});
