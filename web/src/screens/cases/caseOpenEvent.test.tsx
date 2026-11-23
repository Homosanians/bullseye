import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { SHED_DOOR_EVENT } from '../../api/mockPhase1b';
import { AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { stubViewportWidth } from '../../test/viewport';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { eventHref, EVENTS_HREF, linkedEventOf } from '../events/eventsAddress';
import { AddToCaseDialog } from './AddToCaseDialog';
import { CasePage } from './CasePage';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function mockApi(): ApiClient {
  return createApiClient({ fetch: createMockControlPlane(Date.now(), {}).fetch });
}

function renderWith(api: ApiClient, ui: React.ReactNode) {
  return render(
    <ApiContext value={api}>
      <AsAdmin>{ui}</AsAdmin>
    </ApiContext>,
  );
}

function quietPlayer() {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
}

test("the case player offers Open event for a clip added from an event, and not for a time range's", async () => {
  quietPlayer();
  const api = mockApi();
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();
  const [fromEvent, fromRange] = (await api.getCase('shed-break-in')).clips;
  if (!fromEvent || !fromRange) throw new Error('the mock case has no clips');
  expect(fromEvent.eventId).toBe(SHED_DOOR_EVENT);
  expect(fromRange.eventId ?? null).toBeNull();

  const plays = await screen.findAllByRole('button', { name: /^Play the clip from Shed/ });
  await user.click(plays[0] as HTMLElement);
  const actions = await screen.findByRole('group', { name: 'Clip actions' });
  const open = within(actions).getByRole('link', { name: 'Open event' });
  expect(open).toHaveAttribute('title', 'Open the event this clip was added from');

  await user.click(within(actions).getByRole('button', { name: 'Next clip' }));
  await waitFor(() => {
    expect(
      within(screen.getByRole('group', { name: 'Clip actions' })).queryByRole('link', {
        name: 'Open event',
      }),
    ).toBeNull();
  });
  // The other actions keep their places.
  expect(
    within(screen.getByRole('group', { name: 'Clip actions' })).getByRole('link', {
      name: 'Open in timeline',
    }),
  ).toBeInTheDocument();
});

test.each([
  [360, ['Previous clip', 'Next clip', 'Download clip', 'Open event', 'Open in timeline']],
  [
    1440,
    [
      'Previous clip',
      'Next clip',
      'Download clip',
      'Add to case',
      'Open event',
      'Open in timeline',
    ],
  ],
])(
  "at %i px the case player's header holds these actions, so a phone's sheet keeps room for the camera's name",
  async (width, expected) => {
    stubViewportWidth(width);
    quietPlayer();
    const api = mockApi();
    renderWith(api, <CasePage caseId="shed-break-in" />);
    const user = userEvent.setup();

    const plays = await screen.findAllByRole('button', { name: /^Play the clip from Shed/ });
    await user.click(plays[0] as HTMLElement);
    const actions = await screen.findByRole('group', { name: 'Clip actions' });
    await waitFor(() => {
      expect(
        [...actions.querySelectorAll('button, a')].map((each) => each.getAttribute('aria-label')),
      ).toEqual(expected);
    });
    // The title is the camera's name, in the same title bar.
    expect(screen.getByRole('heading', { name: 'Shed' })).toBeInTheDocument();
  },
);

test('Open event goes to that event on the Events page, which finds it', async () => {
  quietPlayer();
  const api = mockApi();
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();

  const plays = await screen.findAllByRole('button', { name: /^Play the clip from Shed/ });
  await user.click(plays[0] as HTMLElement);
  const open = await screen.findByRole('link', { name: 'Open event' });

  const href = open.getAttribute('href') ?? '';
  expect(href).toBe(eventHref(SHED_DOOR_EVENT));
  // The Events page reads the event from the rest of its address, as a notice's link.
  expect(href.startsWith(EVENTS_HREF)).toBe(true);
  expect(linkedEventOf(href.slice(EVENTS_HREF.length))).toBe(SHED_DOOR_EVENT);
  const hit = await api.getEventHit(SHED_DOOR_EVENT);
  expect(hit.event).toMatchObject({ id: SHED_DOOR_EVENT, cameraId: 'shed' });
});

test("a clip added from an event's player keeps the event, and one of a time range none", async () => {
  const api = mockApi();
  const user = userEvent.setup();
  const playhead = Date.parse('2026-10-22T14:03:10.000Z');
  const added = vi.fn();
  const first = renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={playhead}
      stream="main"
      eventId={SHED_DOOR_EVENT}
      onClose={vi.fn()}
      onAdded={added}
    />,
  );
  await chooseOption('Case', 'Parcel', user);
  await user.click(screen.getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(added).toHaveBeenCalledTimes(1);
  });
  first.unmount();

  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={playhead + 600_000}
      stream="main"
      onClose={vi.fn()}
      onAdded={added}
    />,
  );
  await chooseOption('Case', 'Parcel', user);
  await user.click(screen.getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(added).toHaveBeenCalledTimes(2);
  });

  const clips = (await api.getCase('parcel')).clips;
  expect(clips.map((clip) => clip.eventId ?? null)).toEqual([SHED_DOOR_EVENT, null]);
});
