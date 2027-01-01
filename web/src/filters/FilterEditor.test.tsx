import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import {
  PROBLEM_FILTER_IN_USE,
  PROBLEM_TOO_MANY_PREVIEWS,
  type FilterRule,
  type FilterCondition,
  type FilterSubscription,
  type Me,
  type SavedFilter,
} from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { chooseOption } from '../test/chooseOption';
import { stubViewportWidth } from '../test/viewport';
import { FilterEditor, newFilterDraft } from './FilterEditor';
import { PREVIEW_WAIT_MS } from './useFilterPreview';

afterEach(() => {
  vi.useRealTimers();
});

const VIEWER: Me = { ...ADMIN_ME, id: 'vic', name: 'Vic', isAdmin: false, level: 'viewOnly' };

const DOOR: SavedFilter = {
  id: 'door',
  name: 'Entrance door',
  visibility: 'public',
  builtIn: null,
  ownerUserId: null,
  createdBy: 'you',
  conditions: {
    version: 1,
    all: [
      { kind: 'camera', include: ['gate'], leaveOut: [], hidden: 2 },
      { kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.6 },
      { kind: 'dwell', zones: [{ name: 'Porch' }], seconds: 10 },
      { kind: 'any_of', groups: [[{ kind: 'counted' }]] },
    ],
  },
  revision: 3,
  created: '2026-11-01T00:00:00Z',
  updated: '2026-11-01T00:00:00Z',
  hiddenCameras: 2,
};

const MINE: SavedFilter = {
  ...DOOR,
  id: 'mine',
  name: 'My vehicles',
  visibility: 'private',
  ownerUserId: 'vic',
  conditions: { version: 1, all: [{ kind: 'label', include: ['car'], leaveOut: [] }] },
};

const DETECTIONS: SavedFilter = {
  ...DOOR,
  id: '00000000000000000000000000000002',
  name: 'Detections',
  builtIn: 'detections',
  hiddenCameras: 0,
  conditions: { version: 1, all: [{ kind: 'label', include: [], leaveOut: [] }] },
};

interface Sent {
  method: string;
  path: string;
  body?: unknown;
}

type Answer = { status: number; body?: unknown; headers?: Record<string, string> };

/** A box answering the editor's routes; `answer` may override any of them. */
function stubBox(answer: (sent: Sent) => Answer | undefined = () => undefined) {
  const sent: Sent[] = [];
  let subscription: FilterSubscription | null = null;
  let rules: FilterRule[] = [];
  /** The filter as it is stored: the one opened (`edit`), then what a PUT made of it. */
  let stored: SavedFilter | null = null;
  const api = createApiClient({
    fetch: (input, init) => {
      const url = new URL(input, 'https://box.example');
      const path = url.pathname.replace(/^\/api\/v1\//, '');
      const method = init?.method ?? 'GET';
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined;
      const one: Sent = { method, path, ...(body === undefined ? {} : { body }) };
      sent.push(one);
      const json = (status: number, value?: unknown, headers: Record<string, string> = {}) =>
        Promise.resolve(
          value === undefined
            ? new Response(null, { status })
            : new Response(JSON.stringify(value), {
                status,
                headers: {
                  'content-type': status >= 400 ? 'application/problem+json' : 'application/json',
                  ...headers,
                },
              }),
        );
      const own = answer(one);
      if (own) return json(own.status, own.body, own.headers);
      const route = `${method} ${path}`;
      if (/^GET devices\/[^/]+\/zones$/.test(route)) return json(200, []);
      if (route === 'GET events/kinds') return json(200, { items: [] });
      if (/^GET filters\/[^/]+\/preview$/.test(route))
        return json(200, { count: 12, capped: false, rows: [] });
      if (route === 'POST filters/preview') return json(200, { count: 4, capped: false, rows: [] });
      if (/^GET filters\/[^/]+\/subscription$/.test(route))
        return json(200, { subscription, urgency: 'normal' });
      if (/^PUT filters\/[^/]+\/subscription$/.test(route)) {
        const draft = body as Partial<FilterSubscription>;
        subscription = {
          id: 'sub-1',
          userId: 'you',
          filterId: path.split('/')[1] ?? '',
          channels: draft.channels ?? ['push'],
          level: draft.level ?? 'normal',
          breakSeconds: draft.breakSeconds ?? null,
          quietHours: draft.quietHours ?? null,
          setBy: 'self',
          setByUserId: null,
          policy: 'may_leave',
          pausedUntil: draft.pausedUntil ?? null,
          mayLeave: true,
          followsLevel: !draft.channels,
          nudge: draft.nudge ?? 0,
          urgency: 'normal',
        };
        return json(200, subscription);
      }
      if (/^GET filters\/[^/]+\/rules$/.test(route)) return json(200, rules);
      if (/^POST filters\/[^/]+\/rules$/.test(route)) {
        const draft = body as { kind: string; params?: Record<string, unknown> };
        const made: FilterRule = {
          id: `rule-${draft.kind}`,
          filterId: 'door',
          kind: draft.kind,
          params: draft.params ?? {},
          on: true,
          offUntil: null,
          madeByUserId: 'you',
          created: '2026-11-06T10:00:00.000Z',
          updated: '2026-11-06T10:00:00.000Z',
        };
        rules = [...rules, made];
        return json(201, made);
      }
      if (/^PUT filters\/[^/]+\/rules\/[^/]+$/.test(route)) {
        const change = body as Partial<FilterRule>;
        const id = path.split('/')[3];
        rules = rules.map((rule) => (rule.id === id ? { ...rule, ...change } : rule));
        return json(
          200,
          rules.find((rule) => rule.id === id),
        );
      }
      if (/^GET filters\/[^/]+$/.test(route) && stored !== null) return json(200, stored);
      if (/^PUT filters\/[^/]+$/.test(route)) {
        stored = { ...DOOR, id: path.split('/')[1] as string, ...(body as object) };
        return json(200, stored);
      }
      if (route === 'POST filters')
        return json(201, { ...MINE, id: 'made', ...(body as object), revision: 1 });
      if (/^DELETE filters\/[^/]+\/rules\/[^/]+$/.test(route)) {
        const id = path.split('/')[3];
        rules = rules.filter((rule) => rule.id !== id);
        return json(204);
      }
      if (/^DELETE filters\/[^/]+$/.test(route)) return json(204);
      return json(404, { type: 'about:blank', title: 'Not found', status: 404 });
    },
  });
  return {
    api,
    sent,
    store: (filter: SavedFilter) => {
      stored = filter;
    },
  };
}

function edit(
  filter: SavedFilter,
  box: ReturnType<typeof stubBox>,
  me: Me = ADMIN_ME,
  handlers: Partial<{ onSavedAs: () => void; onChanged: () => void; onDeleted: () => void }> = {},
) {
  const props = {
    onSavedAs: vi.fn(),
    onChanged: vi.fn(),
    onDeleted: vi.fn(),
    ...handlers,
  };
  box.store(filter);
  render(
    <ApiContext value={box.api}>
      <AsAdmin me={me}>
        <FilterEditor
          filter={filter}
          cameras={[
            { id: 'gate', name: 'Gate' },
            { id: 'yard', name: 'Yard' },
          ]}
          search={{ cameras: ['yard'], sources: [], types: [] }}
          {...props}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { ...props, user: userEvent.setup() };
}

const posted = (box: ReturnType<typeof stubBox>, method: string, path: RegExp) =>
  box.sent.filter((one) => one.method === method && path.test(one.path));

/** A setting card of the page ("Objects", "Notify me"): a region named by its title. */
const card = (name: string) => screen.findByRole('region', { name });

test('one page: Where, What and Then with every condition shown in place, no panels and no Done', async () => {
  edit(DOOR, stubBox());
  const editor = screen.getByRole('region', { name: 'Entrance door: conditions' });
  for (const name of ['Where', 'What', 'Then'])
    expect(within(editor).getByRole('group', { name })).toBeInTheDocument();
  expect(within(editor).queryByRole('button', { name: 'Done' })).toBeNull();
  expect(within(editor).queryByRole('button', { name: 'Back' })).toBeNull();
  // Cameras, in place: the tree, the hidden ones said and kept.
  const cameras = await card('Cameras');
  expect(within(cameras).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(
    within(editor).getByText("Cameras: + 2 cameras you can't see. They are kept."),
  ).toBeInTheDocument();
  // Objects: a chip each, one switch for "only events with a detected object", its least score.
  const objects = await card('Objects');
  expect(
    within(objects).getByRole('button', { name: /Person/, pressed: true }),
  ).toBeInTheDocument();
  expect(
    within(objects).getByRole('switch', { name: 'Only events with a detected object' }),
  ).toBeChecked();
  expect(within(objects).getByRole('combobox', { name: 'Least confidence' })).toHaveTextContent(
    '60%',
  );
  // A stateful condition is its own card; "Counted from when it was created." is its (i).
  const dwell = await card('Stays in a zone');
  expect(within(dwell).getByRole('spinbutton', { name: 'Stays at least' })).toHaveValue(10);
  expect(within(dwell).getByRole('button', { name: 'Remove Stays in a zone' })).toBeInTheDocument();
  expect(
    within(editor).getByText(/^Kept as it is, saved unchanged: Any of these groups/),
  ).toBeInTheDocument();
  // The saved filter's own preview.
  expect(
    await screen.findByText('Would have matched 12 times in the last 24 h'),
  ).toBeInTheDocument();
});

test('a change is a draft: its preview is asked after a pause, and Save writes the conditions as they are', async () => {
  const box = stubBox();
  const { user, onChanged } = edit(DOOR, box);
  await screen.findByText('Would have matched 12 times in the last 24 h');
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  await user.click(screen.getByRole('menuitem', { name: 'Count in a zone' }));
  // The new condition is its own card, in place.
  expect(await card('Count in a zone')).toBeInTheDocument();
  // A draft: Discard and Save say so; no line of its own.
  expect(screen.getByRole('button', { name: 'Discard' })).toBeInTheDocument();
  expect(screen.queryByText(/^Not saved/)).toBeNull();
  await waitFor(
    () => {
      expect(posted(box, 'POST', /^filters\/preview$/)).toHaveLength(1);
    },
    { timeout: PREVIEW_WAIT_MS * 4 },
  );
  expect(
    await screen.findByText('Would have matched 4 times in the last 24 h'),
  ).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onChanged).toHaveBeenCalled();
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; hidden?: number }[] };
  };
  // The hidden cameras' count and the OR group go back as they were read.
  expect(put.conditions.all.map((one) => one.kind)).toEqual([
    'camera',
    'label',
    'dwell',
    'any_of',
    'count',
  ]);
  expect(put.conditions.all[0]?.hidden).toBe(2);
});

test('a busy box (429) is waited on calmly, the last count kept', async () => {
  let busy = true;
  const box = stubBox((sent) =>
    sent.method === 'POST' && sent.path === 'filters/preview' && busy
      ? {
          status: 429,
          body: { type: PROBLEM_TOO_MANY_PREVIEWS, title: 'Too many previews', status: 429 },
          headers: { 'Retry-After': '1' },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await screen.findByText('Would have matched 12 times in the last 24 h');
  await user.click(screen.getByRole('switch', { name: 'Only events with a detected object' }));
  expect(
    await screen.findByText('Bullseye is counting other previews; trying again in 1 s.'),
  ).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
  busy = false;
  expect(
    await screen.findByText('Would have matched 4 times in the last 24 h', undefined, {
      timeout: 4000,
    }),
  ).toBeInTheDocument();
});

test('the 422s are shown at their fields: the name, a condition', async () => {
  const box = stubBox((sent) =>
    sent.method === 'PUT' && sent.path === 'filters/door'
      ? {
          status: 422,
          body: {
            type: 'urn:bullseye:problem:validation',
            title: 'The filter was not saved',
            status: 422,
            errors: [
              { path: 'name', message: 'Another filter has this name.' },
              {
                path: 'conditions.all[2]',
                message: 'Porch has 8 dwell thresholds in use: 5, 10, 15.',
              },
            ],
          },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await user.clear(screen.getByRole('textbox', { name: 'Name' }));
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Gate');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Another filter has this name.')).toBeInTheDocument();
  // A 4xx: Save is on again, the errors at their fields.
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
  const dwell = await card('Stays in a zone');
  expect(within(dwell).getByRole('alert')).toHaveTextContent('Porch has 8 dwell thresholds in use');
});

const ZONE_OF_GATE = {
  id: 'drive',
  name: 'Dune',
  kind: 'zone',
  points: [],
  labels: [],
  schedule: null,
  minBoxHeight: null,
  color: 'zone-1',
};
const withGateZones = (sent: Sent): Answer | undefined =>
  sent.method === 'GET' && sent.path === 'devices/gate/zones'
    ? { status: 200, body: [ZONE_OF_GATE] }
    : undefined;

test('cameras: a row each in one tree, its choice at the row end; the hidden cameras are kept on save', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(DOOR, box);
  const cameras = await card('Cameras');
  const tree = within(cameras).getByRole('group', { name: 'Cameras' });
  expect(within(tree).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  // The choice is a quiet select on the ticked row, never a wide strip under it.
  expect(await within(cameras).findByRole('combobox', { name: 'Gate: where' })).toHaveTextContent(
    'Whole picture',
  );
  // Yard ticked: on its whole picture, beside Gate; the 2 cameras I can't see go back as read.
  await user.click(within(tree).getByRole('checkbox', { name: 'Yard' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; include?: string[]; hidden?: number }[] };
  };
  expect(put.conditions.all[0]).toMatchObject({
    kind: 'camera',
    include: ['gate', 'yard'],
    hidden: 2,
  });
});

test('cameras: a camera in one of its zones is written as its own group', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(DOOR, box);
  const cameras = await card('Cameras');
  await within(cameras).findByRole('combobox', { name: 'Gate: where' });
  await chooseOption('Gate: where', 'Dune', user);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; groups?: unknown }[] };
  };
  expect(put.conditions.all[0]).toEqual({
    kind: 'any_of',
    groups: [
      [
        { kind: 'camera', include: ['gate'], leaveOut: [] },
        { kind: 'zone', include: [{ id: 'drive' }], leaveOut: [] },
        // The object condition again: the person in the zone is the one with the label.
        { kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.6 },
      ],
    ],
  });
});

test('with a zone picked, "While the camera is turned: stay silent" is a switch, off by default; on, the zone says so', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(DOOR, box);
  const cameras = await card('Cameras');
  await within(cameras).findByRole('combobox', { name: 'Gate: where' });
  // On the whole picture there is no zone to pause: no row.
  expect(
    within(cameras).queryByRole('switch', { name: 'While the camera is turned: stay silent' }),
  ).toBeNull();
  await chooseOption('Gate: where', 'Dune', user);
  const silent = within(cameras).getByRole('switch', {
    name: 'While the camera is turned: stay silent',
  });
  expect(silent).not.toBeChecked();
  await user.click(silent);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; groups?: FilterCondition[][] }[] };
  };
  expect(put.conditions.all[0]?.groups?.[0]?.[1]).toEqual({
    kind: 'zone',
    include: [{ id: 'drive' }],
    leaveOut: [],
    wholeFrameWhenPtzAway: false,
  });
});

test('a 422 at the cameras is said in the Cameras card', async () => {
  const box = stubBox((sent) =>
    sent.method === 'PUT' && sent.path === 'filters/door'
      ? {
          status: 422,
          body: {
            type: 'urn:bullseye:problem:validation',
            title: 'The filter was not saved',
            status: 422,
            errors: [{ path: 'conditions.all[0]', message: 'A camera here is gone.' }],
          },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await user.clear(screen.getByRole('textbox', { name: 'Name' }));
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Gate');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const cameras = await card('Cameras');
  expect(await within(cameras).findByRole('alert')).toHaveTextContent('A camera here is gone.');
});

test('a filter that is still an alert rule or a view says editing comes with the switch-over', async () => {
  const box = stubBox((sent) =>
    sent.method === 'PUT' && sent.path === 'filters/door'
      ? {
          status: 409,
          body: { type: PROBLEM_FILTER_IN_USE, title: 'In use', status: 409 },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await user.click(screen.getByRole('switch', { name: 'Only events with a detected object' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Editing comes with the switch-over.')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
});

test('save as filter makes a new one with the search kept, from any list; public is for admins only', async () => {
  const box = stubBox();
  const { user, onSavedAs } = edit(DETECTIONS, box, VIEWER);
  // A built-in: no Delete, no name to edit; Save is off with nothing to save.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(screen.queryByRole('button', { name: /^Delete/ })).toBeNull();
  expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save as copy' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
  expect(within(dialog).queryByRole('radiogroup', { name: 'Who sees it' })).toBeNull();
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'My vehicles');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(posted(box, 'POST', /^filters$/)[0]?.body).toEqual({
    name: 'My vehicles',
    visibility: 'private',
    conditions: {
      version: 1,
      all: [
        { kind: 'label', include: [], leaveOut: [] },
        { kind: 'camera', include: ['yard'], leaveOut: [] },
      ],
    },
  });
});

test('delete asks first, red as a text link; a viewer deletes their own private filter', async () => {
  const box = stubBox();
  const { user, onDeleted } = edit(MINE, box, VIEWER);
  const link = screen.getByRole('button', { name: 'Delete filter' });
  expect(link.className).toMatch(/danger/i);
  await user.click(link);
  const confirm = await screen.findByRole('dialog', { name: 'Delete My vehicles?' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(onDeleted).toHaveBeenCalled();
  });
  expect(posted(box, 'DELETE', /^filters\/mine$/)).toHaveLength(1);
});

test('a refused delete marks the Delete link, never a red line, and the link then goes for good', async () => {
  // A refusal is a mark on its control (README rule 23).
  const box = stubBox((sent) =>
    sent.method === 'DELETE' && sent.path === 'filters/door'
      ? {
          status: 409,
          body: {
            type: 'https://bullseye.local/problems/builtin-rule',
            title: 'A built-in filter cannot be changed or deleted',
            status: 409,
          },
        }
      : undefined,
  );
  const { user, onDeleted } = edit(DOOR, box);
  await user.click(screen.getByRole('button', { name: 'Delete filter' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Entrance door?' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Delete Entrance door?' })).toBeNull();
  });

  const link = await screen.findByRole('button', { name: 'Delete filter' });
  await waitFor(() => {
    expect(link).toHaveAttribute('data-save-failed');
  });
  expect(link).toBeDisabled();
  expect(link).toHaveAccessibleDescription(/cannot be changed or deleted/);
  expect(screen.queryByRole('alert')).toBeNull();
  // Said once, in a hidden polite region only.
  expect(screen.getByText(/cannot be changed or deleted/).closest('.sr-only')).not.toBeNull();
  expect(onDeleted).not.toHaveBeenCalled();

  // The mark's time ends: the link goes, as the box will not delete this filter.
  fireEvent(link, new Event('webkitAnimationEnd', { bubbles: true }));
  expect(screen.queryByRole('button', { name: 'Delete filter' })).toBeNull();
});

test('a refused save marks Save, never a red line', async () => {
  const box = stubBox((sent) =>
    sent.method === 'PUT' && sent.path === 'filters/door'
      ? {
          status: 403,
          body: {
            type: 'about:blank',
            title: 'Only an admin changes a public filter',
            status: 403,
          },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await user.type(screen.getByRole('textbox', { name: 'Name' }), '!');
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);

  await waitFor(() => {
    expect(save).toHaveAttribute('data-save-failed');
  });
  expect(save).toHaveAccessibleDescription(/Only an admin changes a public filter/);
  expect(screen.queryByRole('alert')).toBeNull();
});

test('a viewer reads a public filter: no Delete, no rules, no one else to notify; Save is for their own notifications', async () => {
  edit(DOOR, stubBox(), VIEWER);
  await screen.findByText('Would have matched 12 times in the last 24 h');
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(screen.queryByRole('button', { name: /^Delete/ })).toBeNull();
  expect(screen.queryByRole('region', { name: 'For everyone' })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Notify others' })).toBeNull();
  expect(await card('Notify me')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeInTheDocument();
});

test('notify me: a switch on its card, its settings as rows under it, written by the one Save', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const notify = await card('Notify me');
  const on = await within(notify).findByRole('switch', { name: 'Notify me' });
  expect(on).not.toBeChecked();
  expect(within(notify).queryByRole('combobox', { name: 'For me' })).toBeNull();
  await user.click(on);
  // A draft until Save (one Save): nothing is written yet, no Save of its own.
  expect(posted(box, 'PUT', /^filters\/door\/subscription$/)).toHaveLength(0);
  expect(within(notify).queryByRole('button', { name: 'Save' })).toBeNull();
  // No stray words beside the switch.
  expect(within(notify).queryByText(/, normal/i)).toBeNull();
  // Quiet hours are the user's own, in Settings: none here.
  expect(within(notify).queryByRole('switch', { name: 'Quiet hours' })).toBeNull();
  // The urgency is the filter's: none per subscription at rest.
  expect(within(notify).queryByRole('combobox', { name: 'Urgency' })).toBeNull();
  // The camera's default first, read whole.
  expect(within(notify).getByRole('combobox', { name: 'At most once every' })).toHaveTextContent(
    "Camera's default",
  );
  await chooseOption('At most once every', '5 min', user);
  // Its channels, under More: as in Settings until made this filter's own (a visible override).
  await user.click(within(notify).getByRole('button', { name: 'More' }));
  // For me, hidden under More: one level louder or quieter than the filter's urgency.
  expect(within(notify).getByRole('combobox', { name: 'For me' })).toHaveTextContent(
    'As the filter',
  );
  await chooseOption('For me', 'One level louder', user);
  expect(within(notify).getByRole('combobox', { name: 'Channels' })).toHaveTextContent(
    /^As in Settings/,
  );
  await chooseOption('Channels', 'Custom for this filter', user);
  await user.click(within(notify).getByRole('checkbox', { name: 'E-mail' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/subscription$/)).toHaveLength(1);
  });
  expect(posted(box, 'PUT', /^filters\/door\/subscription$/)[0]?.body).toMatchObject({
    channels: ['push', 'email'],
    nudge: 1,
    breakSeconds: 300,
  });
  // The filter itself did not change: only the subscription is written.
  expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(0);
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  });
});

test('notify me off: Save leaves the subscription', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const notify = await card('Notify me');
  await user.click(await within(notify).findByRole('switch', { name: 'Notify me' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/subscription$/)[0]?.body).toEqual({
      channels: null,
      nudge: 0,
      breakSeconds: null,
      pausedUntil: null,
    });
  });
});

test('a subscription an admin set and that may not be left cannot be turned off', async () => {
  const set: FilterSubscription = {
    id: 's',
    userId: 'vic',
    filterId: 'door',
    channels: ['email'],
    level: 'normal',
    breakSeconds: null,
    quietHours: null,
    setBy: 'admin',
    setByUserId: 'you',
    policy: 'mandatory',
    pausedUntil: null,
    mayLeave: false,
    followsLevel: false,
    nudge: 0,
    urgency: 'normal',
  };
  const box = stubBox((sent) =>
    sent.method === 'GET' && sent.path === 'filters/door/subscription'
      ? { status: 200, body: { subscription: set, urgency: 'normal' } }
      : undefined,
  );
  edit(DOOR, box, VIEWER);
  const notify = await card('Notify me');
  expect(await within(notify).findByRole('switch', { name: 'Notify me' })).toBeDisabled();
  expect(within(notify).getByText(/may not be left/)).toBeInTheDocument();
});

test('an admin notifies everyone on a public filter, or chosen people: subscriptions set by admin, each may leave', async () => {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  const gate = (await api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <FilterEditor
          filter={gate}
          cameras={[]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={vi.fn()}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const others = await card('Notify others');
  await user.click(await within(others).findByRole('switch', { name: 'Notify others' }));
  expect(within(others).getByRole('radio', { name: 'Everyone' })).toBeChecked();
  expect(
    within(others).getByText('Set by admin: each can change theirs, and leave it.'),
  ).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    const set = await api.listSubscriptions({ filter: gate.id });
    expect(set.map((one) => [one.userId, one.setBy, one.mayLeave]).sort()).toEqual([
      ['ann', 'admin', true],
      ['ben', 'admin', true],
    ]);
  });
  // Everyone is stored, so people added later are notified too.
  expect((await api.getFilterAudience(gate.id)).audience).toBe('everyone');
  // Chosen people: everyone notified now, ticked; Edit ticks them in place under the row.
  await user.click(within(others).getByRole('radio', { name: 'Chosen people' }));
  await user.click(within(others).getByRole('button', { name: 'Edit' }));
  const list = within(others).getByRole('group', { name: 'Who is notified' });
  await user.click(within(list).getByRole('checkbox', { name: 'Ben' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(async () => {
    expect((await api.getFilterAudience(gate.id)).audience).toBe('chosen');
  });
  await waitFor(async () => {
    const set = await api.listSubscriptions({ filter: gate.id });
    expect(set.map((one) => one.userId)).toEqual(['ann']);
  });
});

test('rules: urgency Normal | Important | Critical (normal is no rule), keep footage one switch, and the rules off for everyone for a while', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const rules = await card('For everyone');
  // Each saves at once: an audited change for everyone, not part of the filter's draft.
  await user.click(within(rules).getByRole('switch', { name: 'Keep footage' }));
  await waitFor(() => {
    expect(posted(box, 'POST', /^filters\/door\/rules$/)[0]?.body).toEqual({
      kind: 'keep_footage',
    });
  });
  expect(within(rules).getByRole('radio', { name: 'Normal' })).toBeChecked();
  expect(within(rules).queryByRole('button', { name: 'Remove the rule' })).toBeNull();
  await user.click(within(rules).getByRole('radio', { name: 'Critical' }));
  await waitFor(() => {
    expect(posted(box, 'POST', /^filters\/door\/rules$/)[1]?.body).toEqual({
      kind: 'urgency',
      params: { level: 'critical' },
    });
  });
  // One choice turns every rule of the filter off for everyone, with its end.
  await chooseOption('Rules', 'Off for 24 hours', user);
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/rules\/rule-/)).toHaveLength(2);
  });
  const off = posted(box, 'PUT', /^filters\/door\/rules\/rule-urgency$/)[0]?.body as {
    on: boolean;
    offUntil: string;
  };
  expect(off.on).toBe(false);
  expect(Date.parse(off.offUntil)).toBeGreaterThan(Date.now() + 23 * 3_600_000);
  expect(await within(rules).findByRole('combobox', { name: 'Rules' })).toHaveTextContent(
    /^Off until/,
  );
  // Back to Normal takes the urgency rule away.
  await user.click(within(rules).getByRole('radio', { name: 'Normal' }));
  await waitFor(() => {
    expect(posted(box, 'DELETE', /^filters\/door\/rules\/rule-urgency$/)).toHaveLength(1);
  });
  // None of it made the filter a draft.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

/** The box's answers for a camera that turns, with autotrack on (or off), for the filter's Follow with a PTZ camera. */
function turning(method: string, path: string, caps: unknown, autotrack = true) {
  if (method !== 'GET') return undefined;
  if (/^devices\/(gate|yard)\/ptz\/capabilities$/.test(path)) return { status: 200, body: caps };
  if (/^devices\/(gate|yard)\/settings$/.test(path))
    return {
      status: 200,
      body: {
        revision: 1,
        values: [
          {
            path: 'autotrack.enabled',
            value: autotrack,
            source: 'camera',
            unit: '',
            description: '',
          },
        ],
      },
    };
  return undefined;
}

test('a camera with autotrack off is not offered to follow with: no row while none may', async () => {
  const caps = await createApiClient({ fetch: createMockControlPlane().fetch }).getPtzCapabilities(
    'yard',
  );
  const box = stubBox(({ method, path }) => turning(method, path, caps, false));
  edit(DOOR, box);
  const rules = await card('For everyone');
  await waitFor(() => {
    expect(posted(box, 'GET', /^devices\/gate\/settings$/)).toHaveLength(1);
  });
  expect(within(rules).queryByRole('combobox', { name: 'Follow with a PTZ camera' })).toBeNull();
});

test('follow with a PTZ camera: only a turning camera the filter covers, its rule written at once; Off takes it away', async () => {
  // The gate turns and the filter covers it; the yard turns too, but the filter leaves it out.
  const caps = await createApiClient({ fetch: createMockControlPlane().fetch }).getPtzCapabilities(
    'yard',
  );
  const box = stubBox(({ method, path }) => turning(method, path, caps));
  const { user } = edit(DOOR, box);
  const rules = await card('For everyone');
  const follow = await within(rules).findByRole('combobox', { name: 'Follow with a PTZ camera' });
  expect(follow).toHaveTextContent('Off');
  expect(posted(box, 'GET', /^devices\/yard\/ptz\/capabilities$/)).toHaveLength(0);

  await chooseOption('Follow with a PTZ camera', 'Gate', user);
  await waitFor(() => {
    expect(posted(box, 'POST', /^filters\/door\/rules$/)[0]?.body).toEqual({
      kind: 'ptz_autotrack',
      params: { camera_id: 'gate' },
    });
  });
  await waitFor(() => {
    expect(follow).toHaveTextContent('Gate');
  });
  await chooseOption('Follow with a PTZ camera', 'Off', user);
  await waitFor(() => {
    expect(posted(box, 'DELETE', /^filters\/door\/rules\/rule-ptz_autotrack$/)).toHaveLength(1);
  });
  // Saved at once, for everyone: the filter is no draft.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a camera that may not follow is refused on the picker in the box’s plain words', async () => {
  const caps = await createApiClient({ fetch: createMockControlPlane().fetch }).getPtzCapabilities(
    'yard',
  );
  const words =
    "Autotrack is off for Gate. Switch on Autotrack in the camera's PTZ settings first.";
  const box = stubBox(
    ({ method, path }) =>
      turning(method, path, caps) ??
      (method === 'POST' && path === 'filters/door/rules'
        ? {
            status: 422,
            body: {
              type: 'about:blank',
              title: 'The request cannot be used as it is',
              status: 422,
              errors: [{ path: 'params.camera_id', message: words }],
            },
          }
        : undefined),
  );
  const { user } = edit(DOOR, box);
  const rules = await card('For everyone');
  const follow = await within(rules).findByRole('combobox', { name: 'Follow with a PTZ camera' });
  await chooseOption('Follow with a PTZ camera', 'Gate', user);
  await waitFor(() => {
    expect(follow).toHaveAccessibleDescription(/Autotrack is off for Gate/);
  });
  expect(screen.queryByRole('alert')).toBeNull();
});

test('a migrated "normal" urgency rule reads plainly as Normal; Critical changes that rule', async () => {
  const normal: FilterRule = {
    id: 'rule-old',
    filterId: 'door',
    kind: 'urgency',
    params: { level: 'normal' },
    on: true,
    offUntil: null,
    madeByUserId: null,
    created: '2026-11-06T10:00:00.000Z',
    updated: '2026-11-06T10:00:00.000Z',
  };
  const box = stubBox(({ method, path }) =>
    method === 'GET' && path === 'filters/door/rules'
      ? { status: 200, body: [normal] }
      : method === 'PUT' && path === 'filters/door/rules/rule-old'
        ? { status: 200, body: { ...normal, params: { level: 'critical' } } }
        : undefined,
  );
  const { user } = edit(DOOR, box);
  const rules = await card('For everyone');
  expect(await within(rules).findByRole('radio', { name: 'Normal' })).toBeChecked();
  expect(within(rules).queryByText(/normal rule|migrated/i)).toBeNull();
  await user.click(within(rules).getByRole('radio', { name: 'Critical' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/rules\/rule-old$/)[0]?.body).toMatchObject({
      params: { level: 'critical' },
    });
  });
  expect(posted(box, 'POST', /^filters\/door\/rules$/)).toHaveLength(0);
});

test('a refused rule marks its control, never a red line', async () => {
  const box = stubBox(({ method, path }) =>
    method === 'POST' && path === 'filters/door/rules'
      ? { status: 403, body: { type: 'about:blank', title: 'Administrators only', status: 403 } }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  const rules = await card('For everyone');
  const keep = within(rules).getByRole('switch', { name: 'Keep footage' });
  await user.click(keep);
  await waitFor(() => {
    expect(keep).toHaveAccessibleDescription(/Administrators only/);
  });
  expect(screen.queryByRole('alert')).toBeNull();
});

test('the preview is a quiet line under the name; "See them" shows the newest matches as result cards', async () => {
  const rows = [
    {
      eventId: 'e1',
      cameraId: 'gate',
      at: '2026-11-06T10:00:00.000Z',
      source: 'server_analytics',
      kind: 'person',
      objectId: null,
      label: 'person',
      zones: [],
    },
  ];
  const box = stubBox((sent) =>
    sent.method === 'GET' && sent.path === 'filters/door/preview'
      ? { status: 200, body: { count: 46, capped: false, rows } }
      : sent.method === 'POST' && sent.path === 'filters/preview'
        ? { status: 200, body: { count: 0, capped: false, rows: [] } }
        : undefined,
  );
  const { user } = edit(DOOR, box);
  expect(
    await screen.findByText('Would have matched 46 times in the last 24 h'),
  ).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'See them' }));
  const dialog = await screen.findByRole('dialog', { name: 'Matches in the last 24 h' });
  const strip = within(dialog).getByRole('list', { name: 'Newest matches' });
  expect(within(strip).getAllByRole('listitem')).toHaveLength(1);
  expect(strip).toHaveTextContent('Gate');
  await user.click(within(dialog).getByRole('button', { name: /close/i }));
  await user.click(screen.getByRole('switch', { name: 'Only events with a detected object' }));
  expect(
    await screen.findByText('No matches in the last 24 h', undefined, { timeout: 3000 }),
  ).toBeInTheDocument();
});

test("a converted view's note from the switch-over is shown under its name", async () => {
  edit(
    { ...MINE, note: 'Rule limit removed: open the Front door filter instead.' },
    stubBox(),
    VIEWER,
  );
  expect(
    await screen.findByText('Rule limit removed: open the Front door filter instead.'),
  ).toBeInTheDocument();
});

test('conditions this screen cannot read are not edited: a note, Save leaves them out, no Save as', async () => {
  const box = stubBox();
  const { user, onChanged } = edit({ ...DOOR, conditions: null }, box);
  expect(
    screen.getByText("This filter uses conditions this screen can't edit."),
  ).toBeInTheDocument();
  expect(screen.queryByRole('region', { name: 'Cameras' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeDisabled();
  await user.clear(screen.getByRole('textbox', { name: 'Name' }));
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Front door');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onChanged).toHaveBeenCalled();
  });
  expect(posted(box, 'PUT', /^filters\/door$/)[0]?.body).toEqual({ name: 'Front door' });
});

test('a save that changed no condition leaves the conditions out', async () => {
  const box = stubBox();
  const { user, onChanged } = edit(DOOR, box);
  await user.clear(screen.getByRole('textbox', { name: 'Name' }));
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Porch');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onChanged).toHaveBeenCalled();
  });
  expect(posted(box, 'PUT', /^filters\/door$/)[0]?.body).toEqual({ name: 'Porch' });
});

test("Save as of a filter holding cameras I can't see is refused, with the reason", () => {
  edit(DOOR, stubBox(), VIEWER);
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeDisabled();
  expect(
    screen.getByText("A copy can't take the cameras you can't see: ask an administrator."),
  ).toBeInTheDocument();
});

test('the footer: Save off at rest, on after an edit with Discard; busy while saving, then off again', async () => {
  // Save states live on the button, never a status line.
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const footer = screen.getByRole('group', { name: 'Save' });
  const names = () =>
    within(footer)
      .getAllByRole('button')
      .map((button) => button.textContent);
  const save = () => within(footer).getByRole('button', { name: 'Save' });
  expect(names()).toEqual(['Delete filter', 'Save as copy', 'Save']);
  expect(save()).toBeDisabled();
  expect(within(footer).queryByText('No changes')).toBeNull();
  const detected = () => screen.getByRole('switch', { name: 'Only events with a detected object' });
  await user.click(detected());
  expect(names()).toEqual(['Delete filter', 'Discard', 'Save as copy', 'Save']);
  expect(save()).toBeEnabled();
  // Discard puts the stored filter back: the footer is at rest again.
  await user.click(within(footer).getByRole('button', { name: 'Discard' }));
  expect(names()).toEqual(['Delete filter', 'Save as copy', 'Save']);
  expect(save()).toBeDisabled();
  expect(detected()).toBeChecked();
  // Saving: the button is busy until the box confirms; then the saved state, Save off again.
  await user.click(detected());
  let confirm: (filter: SavedFilter) => void = () => undefined;
  vi.spyOn(box.api, 'updateFilter').mockReturnValue(
    new Promise<SavedFilter>((resolve) => {
      confirm = resolve;
    }),
  );
  await user.click(save());
  expect(save()).toHaveAttribute('aria-busy', 'true');
  expect(screen.queryByText(/Saving|Saved|Not saved/)).toBeNull();
  confirm(DOOR);
  await waitFor(() => {
    expect(save()).not.toHaveAttribute('aria-busy');
  });
  expect(save()).toBeDisabled();
  expect(within(footer).queryByRole('button', { name: 'Discard' })).toBeNull();
});

test("the object condition: chips for the objects, the least confidence a preset, the camera's default first", async () => {
  const box = stubBox();
  const { user } = edit(
    {
      ...DOOR,
      conditions: { version: 1, all: [{ kind: 'label', include: ['person'], leaveOut: [] }] },
    },
    box,
  );
  const objects = await card('Objects');
  // Read whole, never cut short (a truncated "Camera's" placeholder).
  expect(within(objects).getByRole('combobox', { name: 'Least confidence' })).toHaveTextContent(
    "Camera's default",
  );
  await user.click(within(objects).getByRole('button', { name: /Vehicle/ }));
  await chooseOption('Least confidence', '70%', user);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: unknown[] };
  };
  expect(put.conditions.all).toEqual([
    { kind: 'label', include: ['person', 'vehicle'], leaveOut: [], minConfidence: 0.7 },
  ]);
  // Off: any event, the object condition goes.
  await user.click(
    within(objects).getByRole('switch', { name: 'Only events with a detected object' }),
  );
  expect(within(objects).queryByRole('combobox', { name: 'Least confidence' })).toBeNull();
  expect(within(objects).getByRole('button', { name: /Person/ })).toHaveAttribute(
    'aria-pressed',
    'false',
  );
});

test('Add condition offers only the kinds not used yet; each added one is its own card with Remove', async () => {
  const { user } = edit(DOOR, stubBox());
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  const menu = screen.getByRole('menu', { name: 'Conditions to add' });
  // Door has a stay already and no schedule: no second "Stays in a zone"; Schedule is offered.
  expect(within(menu).queryByRole('menuitem', { name: 'Stays in a zone' })).toBeNull();
  await user.click(within(menu).getByRole('menuitem', { name: 'Schedule' }));
  const schedule = await card('Schedule');
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  await user.click(screen.getByRole('menuitem', { name: 'Sources' }));
  const sources = await card('Sources');
  // Only | All except on the card's title line, the list a tree under "All sources".
  expect(within(sources).getByRole('radiogroup', { name: 'Sources' })).toBeInTheDocument();
  expect(within(sources).getByRole('checkbox', { name: 'All sources' })).toBeInTheDocument();
  await user.click(within(schedule).getByRole('button', { name: 'Remove Schedule' }));
  expect(screen.queryByRole('region', { name: 'Schedule' })).toBeNull();
});

test("event types leave out what Objects already picks: our detector's labels, a camera's own kinds kept", async () => {
  const box = stubBox((sent) =>
    sent.method === 'GET' && sent.path === 'events/kinds'
      ? {
          status: 200,
          body: {
            items: [
              { source: 'server_analytics', kind: 'person', class: 'alarm' },
              { source: 'server_analytics', kind: 'vehicle', class: 'alarm' },
              { source: 'onvif_profile_m', kind: 'vehicle', class: 'alarm' },
              { source: 'onvif_profile_m', kind: 'line_cross', class: 'alarm' },
            ],
          },
        }
      : undefined,
  );
  const { user } = edit(DOOR, box);
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Event types' }));
  const kinds = await card('Event types');
  expect(within(kinds).queryByRole('checkbox', { name: 'Person' })).toBeNull();
  expect(within(kinds).getByRole('checkbox', { name: 'Vehicle' })).toBeInTheDocument();
  expect(within(kinds).getByRole('checkbox', { name: 'Line crossing' })).toBeInTheDocument();
});

const ENTERS: SavedFilter = {
  ...DOOR,
  hiddenCameras: 0,
  conditions: {
    version: 1,
    all: [
      { kind: 'camera', include: ['gate'], leaveOut: [] },
      { kind: 'zone', include: [{ id: 'drive' }], leaveOut: [] },
      { kind: 'label', include: ['person'], leaveOut: [] },
      { kind: 'moving', zones: [{ id: 'drive' }], minScore: 0.5 },
    ],
  },
};

test('an older zone condition is moved into the camera list on opening: Save off, and the next Save writes it', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(ENTERS, box);
  const cameras = await card('Cameras');
  expect(await within(cameras).findByRole('combobox', { name: 'Gate: where' })).toHaveTextContent(
    'Dune',
  );
  // Its "moving" over the same zone is the switch, on; nothing says "from an older version".
  const objects = await card('Objects');
  expect(within(objects).getByRole('switch', { name: 'Only moving objects' })).toBeChecked();
  expect(screen.queryByText(/older version/)).toBeNull();
  expect(screen.queryByText(/Kept as it is/)).toBeNull();
  // Opening changed nothing I did: Save off, no Discard.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(screen.queryByRole('button', { name: 'Discard' })).toBeNull();
  // A rename saves the moved conditions with it.
  await user.type(screen.getByRole('textbox', { name: 'Name' }), '!');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as { conditions: unknown };
  expect(put.conditions).toEqual({
    version: 1,
    all: [
      {
        kind: 'any_of',
        groups: [
          [
            { kind: 'camera', include: ['gate'], leaveOut: [] },
            { kind: 'zone', include: [{ id: 'drive' }], leaveOut: [] },
            { kind: 'label', include: ['person'], leaveOut: [] },
            { kind: 'moving', zones: [{ id: 'drive' }], minScore: 0.5 },
          ],
        ],
      },
      { kind: 'label', include: ['person'], leaveOut: [] },
    ],
  });
});

test('only moving objects: the switch writes moving into each camera, over its zones', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit({ ...DOOR, hiddenCameras: 0, conditions: MINE.conditions }, box);
  const cameras = await card('Cameras');
  await user.click(within(cameras).getByRole('checkbox', { name: 'Gate' }));
  await within(cameras).findByRole('combobox', { name: 'Gate: where' });
  await chooseOption('Gate: where', 'Dune', user);
  const objects = await card('Objects');
  await user.click(within(objects).getByRole('switch', { name: 'Only moving objects' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; groups?: { kind: string; zones?: unknown }[][] }[] };
  };
  const group = put.conditions.all.find((one) => one.kind === 'any_of');
  expect(group?.groups?.[0]?.find((one) => one.kind === 'moving')).toEqual({
    kind: 'moving',
    zones: [{ id: 'drive' }],
  });
  // "Moving in a zone" is no condition to add any more.
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  expect(screen.queryByRole('menuitem', { name: 'Moving in a zone' })).toBeNull();
});

test('a zone condition that cannot be moved is kept as it is, without a callout', async () => {
  // A zone no camera has now: moving it would change the events, so it stays, saved unchanged.
  edit(
    {
      ...DOOR,
      hiddenCameras: 0,
      conditions: {
        version: 1,
        all: [{ kind: 'zone', include: [{ id: 'z-gone' }], leaveOut: [] }],
      },
    },
    stubBox(withGateZones),
  );
  expect(await screen.findByText(/^Kept as it is, saved unchanged: Zones/)).toBeInTheDocument();
  expect(screen.queryByText(/older version/)).toBeNull();
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test("an older zone by name is not moved while a camera's zones could not be read", async () => {
  // Yard's zones failed: a Dune there would drop out, so the filter stays as it is.
  const box = stubBox(
    (sent) =>
      withGateZones(sent) ??
      (sent.method === 'GET' && sent.path === 'devices/yard/zones'
        ? { status: 500, body: { title: 'Down', status: 500 } }
        : undefined),
  );
  edit(
    {
      ...DOOR,
      hiddenCameras: 0,
      conditions: {
        version: 1,
        all: [{ kind: 'zone', include: [{ name: 'Dune' }], leaveOut: [] }],
      },
    },
    box,
  );
  expect(await screen.findByText(/^Kept as it is, saved unchanged: Zones/)).toBeInTheDocument();
  const cameras = await card('Cameras');
  expect(within(cameras).queryByRole('combobox', { name: 'Gate: where' })).toBeNull();
});

test('a filter saved without the object in its zones keeps it until Where is edited, then says so', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(
    {
      ...DOOR,
      hiddenCameras: 0,
      conditions: {
        version: 1,
        all: [
          {
            kind: 'any_of',
            groups: [
              [
                { kind: 'camera', include: ['gate'], leaveOut: [] },
                { kind: 'zone', include: [{ id: 'drive' }], leaveOut: [] },
              ],
            ],
          },
          { kind: 'label', include: ['person'], leaveOut: [] },
        ],
      },
    },
    box,
  );
  const words = 'Now the object in a zone must be the one with the label.';
  const objects = await card('Objects');
  // An edit elsewhere never narrows it.
  await user.click(within(objects).getByRole('button', { name: /Vehicle/ }));
  expect(screen.queryByText(words)).toBeNull();
  const cameras = await card('Cameras');
  await user.click(within(cameras).getByRole('checkbox', { name: 'Yard' }));
  expect(await within(cameras).findByText(words)).toBeInTheDocument();
});

test('more conditions than the box takes: Save is off, the reason on the button', async () => {
  const many = Array.from({ length: 33 }, (_, at) => [
    { kind: 'source' as const, include: [`s${String(at)}`], leaveOut: [] },
  ]);
  const { user } = edit(
    {
      ...DOOR,
      hiddenCameras: 0,
      conditions: { version: 1, all: [{ kind: 'any_of', groups: many }] },
    },
    stubBox(),
  );
  await user.type(screen.getByRole('textbox', { name: 'Name' }), '!');
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();
  expect(save).toHaveAttribute(
    'title',
    expect.stringMatching(/^Too many conditions to save: at most 32/),
  );
});

test("a condition's zones are only those of the cameras picked", async () => {
  const yardZone = { ...ZONE_OF_GATE, id: 'y-path', name: 'Path' };
  const box = stubBox(
    (sent) =>
      withGateZones(sent) ??
      (sent.method === 'GET' && sent.path === 'devices/yard/zones'
        ? { status: 200, body: [yardZone] }
        : undefined),
  );
  const { user } = edit(
    {
      ...DOOR,
      hiddenCameras: 0,
      conditions: {
        version: 1,
        all: [{ kind: 'dwell', zones: [], seconds: 10 }],
      },
    },
    box,
  );
  const dwell = await card('Stays in a zone');
  // No camera picked: every camera's zones.
  expect(await within(dwell).findByRole('checkbox', { name: 'Path' })).toBeInTheDocument();
  expect(within(dwell).getByRole('checkbox', { name: 'Dune' })).toBeInTheDocument();
  // Gate picked: its Dune, never the Yard's Path.
  const cameras = await card('Cameras');
  await user.click(within(cameras).getByRole('checkbox', { name: 'Gate' }));
  const picked = await card('Stays in a zone');
  expect(within(picked).queryByRole('checkbox', { name: 'Path' })).toBeNull();
  expect(within(picked).getByRole('checkbox', { name: 'Dune' })).toBeInTheDocument();
});

test('on a phone the editor is the same single column, its foot at the end', () => {
  stubViewportWidth(375);
  try {
    edit(DOOR, stubBox());
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByRole('group', { name: 'Where' })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Save' })).toBeInTheDocument();
  } finally {
    vi.unstubAllGlobals();
  }
});

test('a filter I may not change: an edited condition does not turn Save on, my notifications still save', async () => {
  const box = stubBox();
  const { user } = edit(DETECTIONS, box, VIEWER);
  const objects = await card('Objects');
  await user.click(within(objects).getByRole('button', { name: /Person/ }));
  const save = screen.getByRole('button', { name: 'Save' });
  // The draft goes only by Save as copy; Discard puts it back.
  expect(save).toBeDisabled();
  // So a phone, which hides Save as copy while an edit can be saved, keeps it here.
  expect(screen.getByRole('group', { name: 'Save' })).not.toHaveAttribute('data-saving');
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeEnabled();
  expect(screen.getByRole('button', { name: 'Discard' })).toBeInTheDocument();
  const notify = await card('Notify me');
  await user.click(await within(notify).findByRole('switch', { name: 'Notify me' }));
  expect(save).toBeEnabled();
  // With the conditions put back, everything edited can be saved.
  await user.click(within(objects).getByRole('button', { name: /Person/ }));
  expect(screen.getByRole('group', { name: 'Save' })).toHaveAttribute('data-saving');
  await user.click(save);
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/[^/]+\/subscription$/)).toHaveLength(1);
  });
  expect(posted(box, 'PUT', /^filters\/[^/]+$/)).toHaveLength(0);
});

test("Discard puts back a card's Only or All except too: a chip then picks into Only", async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const objects = await card('Objects');
  await user.click(within(objects).getByRole('radio', { name: 'All except' }));
  await user.click(screen.getByRole('button', { name: 'Discard' }));
  const again = await card('Objects');
  expect(within(again).getByRole('radio', { name: 'Only' })).toBeChecked();
  await user.click(within(again).getByRole('button', { name: /Vehicle/ }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door$/)).toHaveLength(1);
  });
  const put = posted(box, 'PUT', /^filters\/door$/)[0]?.body as {
    conditions: { all: { kind: string; include?: string[]; leaveOut?: string[] }[] };
  };
  expect(put.conditions.all.find((one) => one.kind === 'label')).toMatchObject({
    include: ['person', 'vehicle'],
    leaveOut: [],
  });
});

test('"Draw zones…" with a draft asks first: keep editing, or discard and go', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  await user.clear(screen.getByRole('textbox', { name: 'Name' }));
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Gate draft');
  await chooseOption('Gate: where', 'Draw zones…', user);
  const ask = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  await user.click(within(ask).getByRole('button', { name: 'Keep editing' }));
  expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('Gate draft');
  expect(window.location.hash).not.toBe('#/devices/gate');
  await chooseOption('Gate: where', 'Draw zones…', user);
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Leave the filter?' })).getByRole('button', {
      name: 'Discard changes',
    }),
  );
  expect(window.location.hash).toBe('#/devices/gate');
  window.location.hash = '';
});

test('a new filter whose notification is refused stays on the page, its draft and the mark kept; the next Save makes no second filter', async () => {
  let refuse = true;
  const box = stubBox((sent) =>
    refuse && sent.method === 'PUT' && /^filters\/made\/subscription$/.test(sent.path)
      ? { status: 403, body: { type: 'about:blank', title: 'Not now', status: 403 } }
      : undefined,
  );
  const { user, onSavedAs } = edit(newFilterDraft(ADMIN_ME), box);
  const notify = await card('Notify me');
  await user.click(await within(notify).findByRole('switch', { name: 'Notify me' }));
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);
  await waitFor(() => {
    expect(save).toHaveAttribute('data-save-failed');
  });
  expect(onSavedAs).not.toHaveBeenCalled();
  expect(within(notify).getByRole('switch', { name: 'Notify me' })).toBeChecked();
  refuse = false;
  await user.click(save);
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(posted(box, 'POST', /^filters$/)).toHaveLength(1);
  expect(posted(box, 'PUT', /^filters\/made\/subscription$/)).toHaveLength(2);
});

test('what I change after a new filter was made and its notification refused is written to that filter first', async () => {
  let refuse = true;
  const box = stubBox((sent) =>
    refuse && sent.method === 'PUT' && /^filters\/made\/subscription$/.test(sent.path)
      ? { status: 403, body: { type: 'about:blank', title: 'Not now', status: 403 } }
      : undefined,
  );
  const { user, onSavedAs } = edit(newFilterDraft(ADMIN_ME), box);
  const notify = await card('Notify me');
  await user.click(await within(notify).findByRole('switch', { name: 'Notify me' }));
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);
  await waitFor(() => {
    expect(save).toHaveAttribute('data-save-failed');
  });
  const name = screen.getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Yard');
  await user.click(screen.getByRole('checkbox', { name: 'Yard' }));
  refuse = false;
  await user.click(save);
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(posted(box, 'POST', /^filters$/)).toHaveLength(1);
  const written = box.sent
    .filter((one) => one.method === 'PUT')
    .map((one) => ({ path: one.path, body: one.body }));
  expect(written.map((one) => one.path)).toEqual([
    'filters/made/subscription',
    'filters/made',
    'filters/made/subscription',
  ]);
  expect(written[1]?.body).toMatchObject({
    name: 'Yard',
    conditions: { all: [{ kind: 'camera', include: ['yard'], leaveOut: [] }] },
  });
  expect(onSavedAs).toHaveBeenCalledWith(expect.objectContaining({ id: 'made', name: 'Yard' }));
});

test("a module's filter keeps the name and the end its list gives it, and says where they are changed", async () => {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const list = await api.createPlateList({ name: 'Visitors' });
  const filter = (await api.listFilters()).filters.find((one) => one.id === list.ruleId);
  if (!filter) throw new Error('the list has no filter');
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <FilterEditor
          filter={filter}
          cameras={[]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={vi.fn()}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );

  expect(await screen.findByRole('heading', { name: 'Visitors' })).toBeInTheDocument();
  expect(screen.queryByRole('textbox', { name: 'Name' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Delete filter' })).toBeNull();
  expect(
    await screen.findByText(/^Made by Licence plates for its list. Rename or delete it there\./),
  ).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Open Licence plates' })).toHaveAttribute(
    'href',
    '#/plates/lists',
  );
  // What it lets through and whom it tells stay mine to set.
  expect(screen.getByRole('button', { name: 'Add condition' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeInTheDocument();
});
