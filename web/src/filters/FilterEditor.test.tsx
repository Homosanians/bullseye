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
  type FilterSubscription,
  type Me,
  type SavedFilter,
} from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { chooseOption } from '../test/chooseOption';
import { stubViewportWidth } from '../test/viewport';
import { FilterEditor } from './FilterEditor';
import { PREVIEW_WAIT_MS } from './useFilterPreview';

vi.setConfig({ testTimeout: 20_000 });

afterEach(() => {
  vi.useRealTimers();
});

const VIEWER: Me = { ...ADMIN_ME, id: 'vic', name: 'Vic', isAdmin: false, level: 'viewOnly' };

const DOOR: SavedFilter = {
  id: 'door',
  name: 'Входная дверь',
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
  name: 'Мои машины',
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
      if (/^GET filters\/[^/]+\/subscription$/.test(route)) return json(200, { subscription });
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
      if (/^PUT filters\/[^/]+$/.test(route)) return json(200, { ...DOOR, ...(body as object) });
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
  return { api, sent };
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

/** A row of When or Then ("Cameras: Gate, whole picture"): a press opens its panel. */
const openPanel = async (user: ReturnType<typeof userEvent.setup>, label: string) => {
  await user.click(await screen.findByRole('button', { name: new RegExp(`^${label}:`) }));
};

const posted = (box: ReturnType<typeof stubBox>, method: string, path: RegExp) =>
  box.sent.filter((one) => one.method === method && path.test(one.path));

test('every condition shows: the lists, the least score, a stateful one counted from its making, hidden cameras, the rest kept', async () => {
  const { user } = edit(DOOR, stubBox());
  const editor = screen.getByRole('region', { name: 'Входная дверь: conditions' });
  // When: one line a condition, its label and its value; a press opens it.
  expect(within(editor).getByRole('heading', { name: 'When' })).toBeInTheDocument();
  expect(within(editor).getByRole('button', { name: /^Cameras:/ })).toBeInTheDocument();
  expect(
    within(editor).getByRole('button', { name: /^Objects: .*60% or more/ }),
  ).toBeInTheDocument();
  expect(
    within(editor).getByText("Cameras: + 2 cameras you can't see. They are kept."),
  ).toBeInTheDocument();
  expect(within(editor).getByRole('group', { name: 'Kept as it is' })).toHaveTextContent(
    'Any of these groups',
  );
  await openPanel(user, 'Cameras');
  expect(within(editor).getByRole('region', { name: 'Cameras' })).toBeInTheDocument();
  await user.click(within(editor).getByRole('button', { name: 'Back' }));
  await openPanel(user, 'Objects');
  expect(
    within(editor).getByRole('checkbox', { name: 'Only events with a detected object' }),
  ).toBeChecked();
  expect(within(editor).getByRole('spinbutton', { name: 'Least confidence, custom' })).toHaveValue(
    60,
  );
  await user.click(within(editor).getByRole('button', { name: 'Done' }));
  await openPanel(user, 'Stays in a zone');
  const dwell = within(editor).getByRole('group', { name: 'Stays in a zone' });
  expect(within(dwell).getByText('Counted from when it was created.')).toBeInTheDocument();
  expect(within(dwell).getByRole('spinbutton', { name: 'Stays at least' })).toHaveValue(10);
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
  await user.click(screen.getByRole('button', { name: 'Count in a zone' }));
  // The new condition's panel opens.
  const count = screen.getByRole('group', { name: 'Count in a zone' });
  expect(within(count).getByText('Counted from when it was created.')).toBeInTheDocument();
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
  await openPanel(user, 'Objects');
  await user.click(screen.getByRole('checkbox', { name: 'Only events with a detected object' }));
  expect(
    await screen.findByText('The box is counting other previews; trying again in 1 s.'),
  ).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
  busy = false;
  expect(
    await screen.findByText('Would have matched 4 times in the last 24 h', undefined, {
      timeout: 4000,
    }),
  ).toBeInTheDocument();
});

test('the 422s are shown at their fields: the name, a condition, the conditions', async () => {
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
  // The panel that holds the condition opens by itself, its error at its field.
  const dwell = await screen.findByRole('group', { name: 'Stays in a zone' });
  expect(within(dwell).getByRole('alert')).toHaveTextContent('Porch has 8 dwell thresholds in use');
});

const ZONE_OF_GATE = {
  id: 'drive',
  name: 'Dune',
  kind: 'alert',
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
  await openPanel(user, 'Cameras');
  const cameras = screen.getByRole('region', { name: 'Cameras' });
  const tree = within(cameras).getByRole('group', { name: 'Cameras' });
  expect(within(tree).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  // The choice is a small control on the ticked row, never a wide strip under it.
  expect(within(cameras).queryByRole('radiogroup')).toBeNull();
  await user.click(await within(cameras).findByRole('button', { name: 'Gate: Whole picture' }));
  expect(within(cameras).getByRole('radiogroup', { name: 'Gate: where' })).toBeInTheDocument();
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

test('cameras: a camera in some zones is written as its own group; "1 zone" on its row', async () => {
  const box = stubBox(withGateZones);
  const { user } = edit(DOOR, box);
  await openPanel(user, 'Cameras');
  const cameras = screen.getByRole('region', { name: 'Cameras' });
  await user.click(await within(cameras).findByRole('button', { name: 'Gate: Whole picture' }));
  await user.click(within(cameras).getByRole('radio', { name: 'In zones' }));
  await user.click(
    within(within(cameras).getByRole('group', { name: 'Gate: zones, any of' })).getByRole(
      'checkbox',
      { name: 'Dune' },
    ),
  );
  expect(within(cameras).getByRole('button', { name: 'Gate: 1 zone' })).toBeInTheDocument();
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
      ],
    ],
  });
});

test('a 422 at the cameras opens the Cameras panel, its error there', async () => {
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
  const cameras = await screen.findByRole('region', { name: 'Cameras' });
  expect(within(cameras.parentElement as HTMLElement).getByRole('alert')).toHaveTextContent(
    'A camera here is gone.',
  );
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
  await openPanel(user, 'Objects');
  await user.click(screen.getByRole('checkbox', { name: 'Only events with a detected object' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Editing comes with the switch-over.')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
});

test('save as filter makes a new one with the search kept, from any list; public is for admins only', async () => {
  const box = stubBox();
  const { user, onSavedAs } = edit(DETECTIONS, box, VIEWER);
  // A built-in: no Save, no Delete, no name; Save as copy only.
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  expect(screen.queryByRole('button', { name: /^Delete/ })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save as copy' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
  expect(within(dialog).queryByRole('radiogroup', { name: 'Who sees it' })).toBeNull();
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Мои машины');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(posted(box, 'POST', /^filters$/)[0]?.body).toEqual({
    name: 'Мои машины',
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

test('delete asks first; a viewer edits their own private filter, never a public one', async () => {
  const box = stubBox();
  const { user, onDeleted } = edit(MINE, box, VIEWER);
  await user.click(screen.getByRole('button', { name: 'Delete filter' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Мои машины?' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(onDeleted).toHaveBeenCalled();
  });
  expect(posted(box, 'DELETE', /^filters\/mine$/)).toHaveLength(1);
});

test('a refused delete marks the Delete link, never a red line, and the link then goes for good', async () => {
  // F8 item 7: "A built-in filter cannot be changed or deleted" was a red line by a
  // Delete link that could not work. A refusal is a mark on its control (README rule 23).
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
  const confirm = await screen.findByRole('dialog', { name: 'Delete Входная дверь?' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));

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

test('a viewer reads a public filter: no Save, no Delete, no Rules', async () => {
  edit(DOOR, stubBox(), VIEWER);
  await screen.findByText('Would have matched 12 times in the last 24 h');
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  expect(screen.queryByRole('button', { name: /^Delete/ })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Rules' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeInTheDocument();
});

test('notify: on and off for me, its level (critical said for the browser), at most once every, its channels as in Settings or custom', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  const notify = await screen.findByRole('region', { name: 'Notify' });
  const on = await within(notify).findByRole('switch', { name: 'Notify me' });
  expect(on).not.toBeChecked();
  await user.click(on);
  await waitFor(() => {
    expect(on).toBeChecked();
  });
  // Turned on, it follows the level's channels in Settings.
  expect(posted(box, 'PUT', /^filters\/door\/subscription$/)[0]?.body).toEqual({
    channels: null,
    level: 'normal',
  });
  // Its words open its panel: level, at most once every, the pause, channels under More.
  await openPanel(user, 'Notify me');
  const panel = await screen.findByRole('region', { name: 'Notify' });
  await notifyPanel(panel, user);
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/subscription$/)).toHaveLength(2);
  });
  expect(posted(box, 'PUT', /^filters\/door\/subscription$/)[1]?.body).toMatchObject({
    channels: ['push', 'email'],
    level: 'critical',
    breakSeconds: 300,
  });
});

async function notifyPanel(notify: HTMLElement, user: ReturnType<typeof userEvent.setup>) {
  // Quiet hours are the user's own, in Settings: none here.
  expect(within(notify).queryByRole('switch', { name: 'Quiet hours' })).toBeNull();
  // Its channels are said: as in Settings, until made custom for this filter (a visible override).
  expect(within(notify).getByText(/^As in Settings/)).toBeInTheDocument();
  expect(within(notify).queryByRole('checkbox', { name: 'E-mail' })).toBeNull();
  await user.click(within(notify).getByRole('switch', { name: 'Custom for this filter' }));
  await user.click(within(notify).getByRole('checkbox', { name: 'E-mail' }));
  await user.click(within(notify).getByRole('radio', { name: 'Critical' }));
  expect(
    within(notify).getByText('Critical arrives as important in the browser.'),
  ).toBeInTheDocument();
  await user.type(within(notify).getByRole('spinbutton', { name: 'At most once every' }), '5');
  await user.click(within(notify).getByRole('button', { name: 'Save' }));
}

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
  };
  const box = stubBox((sent) =>
    sent.method === 'GET' && sent.path === 'filters/door/subscription'
      ? { status: 200, body: { subscription: set } }
      : undefined,
  );
  edit(DOOR, box, VIEWER);
  const notify = await screen.findByRole('region', { name: 'Notify' });
  expect(
    await within(notify).findByText(/Normal, custom: E-mail, set by admin/),
  ).toBeInTheDocument();
  expect(within(notify).getByRole('switch', { name: 'Notify me' })).toBeDisabled();
  expect(within(notify).getByText(/may not be left/)).toBeInTheDocument();
});

test('an admin notifies everyone on a public filter: subscriptions set by admin, each may leave', async () => {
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
  await openPanel(user, 'Notify others');
  const others = await screen.findByRole('group', { name: 'Notify others' });
  await user.click(within(others).getByRole('button', { name: 'Notify everyone' }));
  await waitFor(async () => {
    const set = await api.listSubscriptions({ filter: gate.id });
    expect(set.map((one) => [one.userId, one.setBy, one.mayLeave]).sort()).toEqual([
      ['ann', 'admin', true],
      ['ben', 'admin', true],
    ]);
  });
  expect(within(others).getByRole('checkbox', { name: 'Ann' })).toBeChecked();
  // Everyone is stored, so people added later are notified too; the card says so.
  expect((await api.getFilterAudience(gate.id)).audience).toBe('everyone');
  expect(
    await within(others).findByText('Everyone (including people added later)'),
  ).toBeInTheDocument();
  // Unticking one makes it the chosen users: the names, no longer everyone.
  await user.click(within(others).getByRole('checkbox', { name: 'Ann' }));
  await user.click(within(others).getByRole('button', { name: 'Save who is notified' }));
  await waitFor(async () => {
    expect((await api.getFilterAudience(gate.id)).audience).toBe('chosen');
  });
  expect(await within(others).findByText('Chosen: Ben')).toBeInTheDocument();
  expect(within(others).queryByText('Everyone (including people added later)')).toBeNull();
});

test('rules: priority is Normal | Urgent (normal is no rule), keep footage one switch, and one Turn off for everyone with its end', async () => {
  const box = stubBox();
  const { user } = edit(DOOR, box);
  // Then: Keep footage a switch on its row; Priority's row opens its panel.
  const then = await screen.findByRole('region', { name: 'Rules' });
  expect(
    await within(then).findByRole('button', { name: /^Priority: Normal/ }),
  ).toBeInTheDocument();
  await user.click(within(then).getByRole('switch', { name: 'Keep footage' }));
  await waitFor(() => {
    expect(posted(box, 'POST', /^filters\/door\/rules$/)[0]?.body).toEqual({
      kind: 'keep_footage',
    });
  });
  await openPanel(user, 'Priority');
  const rules = await screen.findByRole('region', { name: 'Rules' });
  // No switch, no "On.", no "Remove the rule": Normal is the default, no rule at all.
  expect(within(rules).getByRole('radio', { name: 'Normal' })).toBeChecked();
  expect(within(rules).queryByRole('button', { name: 'Remove the rule' })).toBeNull();
  await user.click(within(rules).getByRole('radio', { name: 'Urgent' }));
  await waitFor(() => {
    expect(posted(box, 'POST', /^filters\/door\/rules$/)[1]?.body).toEqual({
      kind: 'priority',
      params: { level: 'urgent' },
    });
  });
  // One secondary button opens the end; every rule of the filter turns off for everyone.
  await user.click(within(rules).getByRole('button', { name: 'Turn off for everyone…' }));
  await chooseOption('Until', 'For 24 hours', user);
  await user.click(within(rules).getByRole('button', { name: 'Turn off' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/rules\/rule-/)).toHaveLength(2);
  });
  const off = posted(box, 'PUT', /^filters\/door\/rules\/rule-priority$/)[0]?.body as {
    on: boolean;
    offUntil: string;
  };
  expect(off.on).toBe(false);
  expect(Date.parse(off.offUntil)).toBeGreaterThan(Date.now() + 23 * 3_600_000);
  expect(await within(rules).findByText(/^Off for everyone until/)).toBeInTheDocument();
  // Back to Normal takes the priority rule away.
  await user.click(within(rules).getByRole('radio', { name: 'Normal' }));
  await waitFor(() => {
    expect(posted(box, 'DELETE', /^filters\/door\/rules\/rule-priority$/)).toHaveLength(1);
  });
});

test('a migrated "normal" priority rule reads plainly as Normal; Urgent changes that rule', async () => {
  const normal: FilterRule = {
    id: 'rule-old',
    filterId: 'door',
    kind: 'priority',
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
        ? { status: 200, body: { ...normal, params: { level: 'urgent' } } }
        : undefined,
  );
  const { user } = edit(DOOR, box);
  expect(await screen.findByRole('button', { name: /^Priority: Normal$/ })).toBeInTheDocument();
  await openPanel(user, 'Priority');
  const rules = await screen.findByRole('region', { name: 'Rules' });
  expect(await within(rules).findByRole('radio', { name: 'Normal' })).toBeChecked();
  // No extra words for a rule that changes nothing.
  expect(within(rules).queryByText(/normal rule|migrated/i)).toBeNull();
  await user.click(within(rules).getByRole('radio', { name: 'Urgent' }));
  await waitFor(() => {
    expect(posted(box, 'PUT', /^filters\/door\/rules\/rule-old$/)[0]?.body).toMatchObject({
      params: { level: 'urgent' },
    });
  });
  expect(posted(box, 'POST', /^filters\/door\/rules$/)).toHaveLength(0);
});

test('the preview is a headline count over the newest matches as result cards; none says so', async () => {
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
  // One quiet line under the name; its matches as result cards one press away.
  expect(
    await screen.findByText('Would have matched 46 times in the last 24 h'),
  ).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'See the matches' }));
  const strip = screen.getByRole('list', { name: 'Newest matches' });
  expect(within(strip).getAllByRole('listitem')).toHaveLength(1);
  expect(strip).toHaveTextContent('Gate');
  await user.click(screen.getByRole('button', { name: 'Back' }));
  await openPanel(user, 'Objects');
  await user.click(screen.getByRole('checkbox', { name: 'Only events with a detected object' }));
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
  expect(within(footer).getByRole('button', { name: 'Delete filter' }).className).not.toMatch(
    /danger/i,
  );
  await openPanel(user, 'Objects');
  await user.click(screen.getByRole('checkbox', { name: 'Only events with a detected object' }));
  expect(names()).toEqual(['Delete filter', 'Save as copy', 'Discard', 'Save']);
  expect(save()).toBeEnabled();
  // Discard puts the stored filter back: the footer is at rest again.
  await user.click(within(footer).getByRole('button', { name: 'Discard' }));
  expect(names()).toEqual(['Delete filter', 'Save as copy', 'Save']);
  expect(save()).toBeDisabled();
  // Saving: the button is busy until the box confirms; then the saved state, Save off again.
  await user.click(screen.getByRole('checkbox', { name: 'Only events with a detected object' }));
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

test("the object condition says what it is: least confidence, the camera's default or a custom value", async () => {
  const { user } = edit(
    {
      ...DOOR,
      conditions: { version: 1, all: [{ kind: 'label', include: ['person'], leaveOut: [] }] },
    },
    stubBox(),
  );
  expect(screen.getByRole('button', { name: /^Objects: Person$/ })).toBeInTheDocument();
  await openPanel(user, 'Objects');
  expect(screen.getByRole('radio', { name: "Camera's default" })).toBeChecked();
  expect(screen.queryByRole('spinbutton', { name: 'Least confidence, custom' })).toBeNull();
  await user.click(screen.getByRole('radio', { name: 'Custom' }));
  expect(screen.getByRole('spinbutton', { name: 'Least confidence, custom' })).toHaveValue(60);
  await user.click(screen.getByRole('button', { name: 'Done' }));
  expect(
    screen.getByRole('button', { name: /^Objects: Person, 60% or more$/ }),
  ).toBeInTheDocument();
});

test('+ Add condition offers only the kinds not used yet, and opens the new one', async () => {
  const { user } = edit(DOOR, stubBox());
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  const offered = screen.getByRole('group', { name: 'Conditions to add' });
  // Door has a stay already and no schedule: no second "Stays in a zone"; Schedule is offered.
  expect(within(offered).queryByRole('button', { name: 'Stays in a zone' })).toBeNull();
  expect(within(offered).getByRole('button', { name: 'Schedule' })).toBeInTheDocument();
  await user.click(within(offered).getByRole('button', { name: 'Schedule' }));
  expect(screen.getByRole('heading', { name: 'Schedule' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Done' }));
  expect(screen.getByRole('button', { name: /^Schedule:/ })).toBeInTheDocument();
});

test('on a phone a panel is a full-screen sheet, Done closes it', async () => {
  stubViewportWidth(375);
  try {
    const { user } = edit(DOOR, stubBox());
    await openPanel(user, 'Cameras');
    const sheet = await screen.findByRole('dialog', { name: 'Cameras' });
    expect(within(sheet).getByRole('region', { name: 'Cameras' })).toBeInTheDocument();
    await user.click(within(sheet).getByRole('button', { name: 'Done' }));
    expect(screen.queryByRole('dialog', { name: 'Cameras' })).toBeNull();
  } finally {
    vi.unstubAllGlobals();
  }
});

test('When and Then are bordered groups of rows: hairlines between rows, a chevron where a row opens, one line saying all must match', async () => {
  const { user } = edit(DOOR, stubBox());
  const editor = screen.getByRole('region', { name: 'Входная дверь: conditions' });
  const when = within(editor).getByRole('group', { name: 'When' });
  expect(within(editor).getByText('All of these must match')).toBeInTheDocument();
  // No heavy AND between the rows: hairlines only.
  expect(when.querySelectorAll('[role="separator"]')).toHaveLength(0);
  for (const row of within(when).getAllByRole('button', { name: /^[^:]+: / })) {
    expect(row.querySelector('[data-chevron]')).not.toBeNull();
  }
  // Switch rows: the label, a short value, the switch at the right end; no info icon on the row.
  const then = within(editor).getByRole('group', { name: 'Then' });
  const keep = await within(then).findByRole('switch', { name: 'Keep footage' });
  const keepRow = keep.closest('[data-switch-row]');
  expect(keepRow).not.toBeNull();
  expect(keepRow?.lastElementChild?.contains(keep)).toBe(true);
  expect(within(keepRow as HTMLElement).queryByRole('button', { name: /Keep footage/ })).toBeNull();
  // "+ Add condition" right under the When group, nothing loose after it.
  const add = within(editor).getByRole('button', { name: 'Add condition' });
  expect(when.nextElementSibling?.contains(add)).toBe(true);
  // The AND dividers stay inside a panel's lists.
  await openPanel(user, 'Objects');
  const dividers = [...editor.querySelectorAll('[role="separator"]')];
  expect(dividers.length).toBeGreaterThan(1);
  for (const divider of dividers) {
    expect(divider).toHaveTextContent('AND');
    expect(divider).toHaveClass('filtersAnd');
    // Something comes after each divider: it never closes the conditions.
    expect(divider.nextElementSibling).not.toBeNull();
  }
});

test('a zone condition from before is its own When row, said plainly in its panel, and kept', async () => {
  const { user } = edit(
    {
      ...DOOR,
      conditions: {
        version: 1,
        all: [{ kind: 'zone', include: [{ id: 'z-gate' }], leaveOut: [] }],
      },
    },
    stubBox(),
  );
  // Its own row: "Zone: Gate on camera Gate"; the Cameras row says the cameras only.
  expect(screen.getByRole('button', { name: /^Cameras: Any camera$/ })).toBeInTheDocument();
  await openPanel(user, 'Zone');
  const note = screen.getByRole('group', { name: 'Zone condition from before' });
  expect(note).toHaveTextContent(
    /^This filter also has a zone condition from before: .+\. It's kept\./,
  );
  expect(note).not.toHaveTextContent(/Edited elsewhere|shown as a condition/);
});
