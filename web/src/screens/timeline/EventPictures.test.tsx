import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import {
  STILL_AT_HEADER,
  StillLoader,
  StillLoaderContext,
  type StillFetch,
} from '../../search/stills';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { rememberFeedChoice } from '../../feed/feedChoice';
import { TimeCell } from '../playback';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';
import { DEFAULT_ZOOM } from '../timeScale';
import { ZoneClock } from '../zoneClock';
import { EventStrip } from './EventStrip';
import { placeThumbs } from './placeThumbs';
import { LONG_PRESS_MS, PREVIEW_DELAY_MS } from './usePreview';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  // These marks are every event of the camera: the Feed's picker on All events.
  rememberFeedChoice('you', 'all');
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: () => 'blob:still', revokeObjectURL: () => undefined }),
  );
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(private readonly callback: () => void) {}
      observe() {
        this.callback();
      }
      unobserve() {}
      disconnect() {}
    },
  );
  // An hour on a vertical scale of 624 with 12 px of room either end: ten pixels a minute.
  Object.defineProperty(HTMLElement.prototype, 'clientHeight', {
    configurable: true,
    get: () => 624,
  });
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
    configurable: true,
    get: () => 624,
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
  Reflect.deleteProperty(HTMLElement.prototype, 'offsetWidth');
});

/**
 * A phone's style sheet, as the strip's probes read it: a card's picture 128 px wide (72 px high)
 * and the gutter from the scale 20 px. jsdom lays nothing out, so the probes are answered here.
 */
function phoneSizes() {
  Object.defineProperty(HTMLElement.prototype, 'offsetWidth', {
    configurable: true,
    get(this: HTMLElement) {
      if (this.style.width === 'var(--strip-picture-cap)') return 128;
      if (this.style.width === 'var(--strip-gutter)') return 20;
      return 0;
    },
  });
}

/** The cards of a phone's strip, top (newest) first. */
async function phoneCards() {
  const strip = await screen.findByRole('group', { name: 'Event pictures' });
  const cards = await within(strip).findAllByTestId('event-thumb');
  return [...cards].sort((a, b) => Number.parseFloat(a.style.top) - Number.parseFloat(b.style.top));
}

function event(
  id: string,
  minutesAgo: number,
  overrides: Partial<BoxEventModel> = {},
): BoxEventModel {
  return {
    id,
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: new Date(NOW - minutesAgo * MINUTE).toISOString(),
    end: new Date(NOW - minutesAgo * MINUTE + 30_000).toISOString(),
    message: 'Gate: person',
    ...overrides,
  };
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });

function scroller(
  events: BoxEventModel[],
  preRollSeconds = 8,
  leadInSeconds = 7,
  more: Partial<TimeScrollerProps> = {},
) {
  const onPlayAt = vi.fn();
  const sockets = fakeSockets();
  const box = createMockControlPlane(NOW);
  const stills: string[] = [];
  const fetch: Fetch = async (input, init) => {
    if (/\/events\?/.test(input)) return json({ items: events });
    const answer = await box.fetch(input, init);
    if (/devices\/gate\/settings$/.test(input) && answer.ok) {
      const body = (await answer.json()) as { values: { path: string; value: unknown }[] };
      for (const one of body.values) if (one.path === 'events.pre_roll') one.value = preRollSeconds;
      return json(body);
    }
    return answer;
  };
  const stillFetch: StillFetch = (url) => {
    stills.push(url);
    return Promise.resolve({
      status: 200,
      headers: {
        get: (name: string) =>
          name === STILL_AT_HEADER ? new URL(url, 'http://x/').searchParams.get('at') : null,
      },
      blob: () => Promise.resolve(new Blob(['jpeg'])),
    });
  };
  // The box's lead-in reaches the page in the session (`me.playback`), the same for every user.
  const me = { ...ADMIN_ME, playback: { eventLeadInSeconds: leadInSeconds } };
  const view = render(
    <AsAdmin me={me}>
      <ApiContext value={createApiClient({ fetch })}>
        <LiveSocketContext value={sockets.create}>
          <StillLoaderContext value={new StillLoader({ fetch: stillFetch })}>
            <TimeScroller
              deviceId="gate"
              eventMarks
              cameraName="Gate"
              onPlayAt={onPlayAt}
              onLive={vi.fn()}
              {...more}
            />
          </StillLoaderContext>
        </LiveSocketContext>
      </ApiContext>
    </AsAdmin>,
  );
  return { ...view, onPlayAt, stills };
}

async function rest(ms: number) {
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, ms));
  });
}

test('hovering a mark shows its picture, kind, time and length, and a press on it plays from the lead-in, not the pre-roll', async () => {
  const { onPlayAt, stills } = scroller([event('a', 20)]);
  const [mark] = await screen.findAllByTestId('event-mark');
  if (!mark) throw new Error('no mark');
  fireEvent.pointerEnter(mark, { pointerType: 'mouse' });
  const preview = await screen.findByTestId(
    'event-preview',
    {},
    { timeout: PREVIEW_DELAY_MS + 1000 },
  );
  expect(preview).toHaveAttribute('role', 'tooltip');
  expect(mark).toHaveAttribute('aria-describedby', preview.id);
  expect(within(preview).getByText('Person')).toBeInTheDocument();
  expect(within(preview).getByText(/30 s/)).toBeInTheDocument();
  // The still of the event's best moment: two seconds after its start.
  const start = NOW - 20 * MINUTE;
  expect(await within(preview).findByRole('img', { name: /^Gate at / })).toHaveAttribute(
    'src',
    'blob:still',
  );
  expect(stills).toEqual([
    `api/v1/devices/gate/footage/still?at=${String(start + 2000)}&stream=sub`,
  ]);
  // The camera's pre-roll is 8 s and the box's lead-in 7 s here: it plays from 7 s before the start.
  await waitFor(async () => {
    await userEvent.click(within(preview).getByRole('button', { name: /^Play Person at / }));
    expect(onPlayAt).toHaveBeenCalledWith(start - 7000);
  });
  expect(screen.queryByTestId('event-preview')).toBeNull();
});

test('a mark lights its icon under a mouse and with the focus, and not under a touch', async () => {
  scroller([event('a', 20)]);
  const [mark] = await screen.findAllByTestId('event-mark');
  if (!mark) throw new Error('no mark');
  expect(mark).not.toHaveAttribute('data-lit');
  expect(within(mark).getByTestId('event-mark-icon')).toBeInTheDocument();
  fireEvent.pointerEnter(mark, { pointerType: 'mouse' });
  // At once, before the preview's delay.
  expect(mark).toHaveAttribute('data-lit');
  fireEvent.pointerLeave(mark, { pointerType: 'mouse' });
  expect(mark).not.toHaveAttribute('data-lit');
  fireEvent.pointerEnter(mark, { pointerType: 'touch' });
  expect(mark).not.toHaveAttribute('data-lit');
  act(() => {
    mark.focus();
  });
  expect(mark).toHaveAttribute('data-lit');
  act(() => {
    mark.blur();
  });
  expect(mark).not.toHaveAttribute('data-lit');
  // Hovering still shows the preview: the lighting does not take its handler.
  fireEvent.pointerEnter(mark, { pointerType: 'mouse' });
  expect(
    await screen.findByTestId('event-preview', {}, { timeout: PREVIEW_DELAY_MS + 1000 }),
  ).toBeInTheDocument();
});

test('a single event and a fold of several are drawn in the same pill', async () => {
  // 20 and 20.05 minutes ago fold into one mark; 40 minutes ago is a mark of its own.
  scroller([event('a', 40), event('b', 20), event('c', 20.05)]);
  const marks = await screen.findAllByTestId('event-mark');
  expect(marks).toHaveLength(2);
  const pills = marks.map((mark) => within(mark).getByTestId('event-mark-icon'));
  const [one, fold] = [
    pills.find((pill) => !pill.hasAttribute('data-fold')),
    pills.find((pill) => pill.hasAttribute('data-fold')),
  ];
  expect(one?.querySelector('svg')).not.toBeNull();
  expect(fold).toHaveTextContent('2');
  expect(one?.className).toBe(fold?.className);
});

test('the preview goes when the pointer leaves the mark and on Escape after a keyboard focus', async () => {
  scroller([event('a', 20)]);
  const [mark] = await screen.findAllByTestId('event-mark');
  if (!mark) throw new Error('no mark');
  fireEvent.pointerEnter(mark, { pointerType: 'mouse' });
  await screen.findByTestId('event-preview', {}, { timeout: PREVIEW_DELAY_MS + 1000 });
  fireEvent.pointerLeave(mark, { pointerType: 'mouse' });
  await waitFor(() => {
    expect(screen.queryByTestId('event-preview')).toBeNull();
  });
  act(() => {
    fireEvent.keyDown(document, { key: 'Tab' });
    mark.focus();
  });
  expect(await screen.findByTestId('event-preview')).toBeInTheDocument();
  fireEvent.keyDown(document, { key: 'Escape' });
  expect(screen.queryByTestId('event-preview')).toBeNull();
});

test('a long press on a mark shows the preview and the tap that ends it opens no dialog', async () => {
  scroller([event('a', 20)]);
  const [mark] = await screen.findAllByTestId('event-mark');
  if (!mark) throw new Error('no mark');
  fireEvent.pointerDown(mark, { pointerType: 'touch', pointerId: 3, clientX: 10, clientY: 10 });
  await rest(LONG_PRESS_MS + 50);
  expect(screen.getByTestId('event-preview')).toBeInTheDocument();
  fireEvent.pointerUp(mark, { pointerType: 'touch', pointerId: 3 });
  fireEvent.click(mark);
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(screen.getByTestId('event-preview')).toBeInTheDocument();
});

test('a touch that moves is a pan and shows no preview', async () => {
  scroller([event('a', 20)]);
  const [mark] = await screen.findAllByTestId('event-mark');
  if (!mark) throw new Error('no mark');
  fireEvent.pointerDown(mark, { pointerType: 'touch', pointerId: 4, clientX: 10, clientY: 10 });
  fireEvent.pointerMove(document, { pointerType: 'touch', pointerId: 4, clientX: 10, clientY: 40 });
  await rest(LONG_PRESS_MS + 50);
  expect(screen.queryByTestId('event-preview')).toBeNull();
});

test("one camera's standing strip is always open and hides what would overlap behind a plus badge", async () => {
  // 20, 21 and 22 minutes ago are 10 px apart: one picture with +2. 40 minutes ago has its own.
  const { onPlayAt } = scroller([event('a', 22), event('b', 21), event('c', 20), event('d', 40)]);
  await screen.findAllByTestId('event-mark');
  // One camera's standing scale always has its pictures: no toggle.
  expect(screen.queryByRole('button', { name: /event pictures/ })).toBeNull();
  const strip = screen.getByRole('group', { name: 'Event pictures' });
  const thumbs = within(strip).getAllByTestId('event-thumb');
  expect(thumbs).toHaveLength(2);
  // A plain line from each mark to its picture: no icon on it.
  const connectors = within(strip).getAllByTestId('event-connector');
  expect(connectors).toHaveLength(2);
  expect(within(strip).queryByTestId('event-connector-icon')).toBeNull();
  // No mark's pill in the strip once its pictures have come (a loading skeleton has a shape), and
  // a kind badge only where the scale does not show the kind: the three folded into one count pill
  // carry it; 40 minutes ago, alone, has its mark's.
  await waitFor(() => {
    expect(strip.querySelectorAll('[data-shape]')).toHaveLength(0);
  });
  const [crowdedThumb, aloneThumb] = thumbs.sort((a, b) =>
    a.hasAttribute('data-hidden') === b.hasAttribute('data-hidden')
      ? 0
      : a.hasAttribute('data-hidden')
        ? -1
        : 1,
  );
  expect(crowdedThumb?.querySelectorAll('[data-kind-badge] [data-kind-icon]')).toHaveLength(1);
  expect(aloneThumb?.querySelector('[data-kind-badge]')).toBeNull();
  expect(strip.querySelectorAll('[data-kind-icon]')).toHaveLength(1);
  // Ten pixels a minute, 12 px of room: 40 minutes ago, level with its mark, a pixel of room
  // either side of the line.
  expect(connectors.map((one) => one.style.top)).toContain(`${String(40 * 10 + 12 - 1)}px`);
  // The strip comes after the scale, on screen (right of it) and on Tab.
  const slider = screen.getByRole('slider', { name: 'Time on the scale' });
  expect(slider.compareDocumentPosition(strip) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  const crowded = within(strip).getByRole('button', { name: /and 2 more events here\. Play$/ });
  expect(crowded).toHaveTextContent('+2');
  // A press plays the earliest of them, from its pre-roll.
  await waitFor(async () => {
    await userEvent.click(crowded);
    expect(onPlayAt).toHaveBeenLastCalledWith(NOW - 22 * MINUTE - 7000);
  });
});

test('a strip picture carries a kind badge only where the scale does not show the kind', async () => {
  // Ten pixels a minute; marks within 44 px fold into a count pill, pictures within 58 px share one.
  scroller([
    // Alone: its mark shows the kind.
    event('a', 5),
    // Same kind, 5 minutes apart: two marks of their own, one picture (+1): the marks show it.
    event('b', 20, { kind: 'vehicle' }),
    event('c', 25, { kind: 'vehicle' }),
    // Same kind, a minute apart: one count pill, a number on the scale.
    event('d', 35),
    event('e', 36),
    // Kinds mixed in one count pill.
    event('f', 51),
    event('g', 50, { kind: 'vehicle' }),
  ]);
  await screen.findAllByTestId('event-mark');
  const strip = screen.getByRole('group', { name: 'Event pictures' });
  const thumbs = await within(strip).findAllByTestId('event-thumb');
  expect(thumbs).toHaveLength(4);
  // Newest first, down the strip: alone, same kind apart, same kind folded, kinds mixed.
  const ordered = [...thumbs].sort(
    (a, b) => Number.parseFloat(a.style.top) - Number.parseFloat(b.style.top),
  );
  expect(ordered.map((thumb) => thumb.querySelector('[data-kind-badge]') !== null)).toEqual([
    false,
    false,
    true,
    true,
  ]);
  // The mixed one shows the kind of the event its picture is from: the earliest, the person.
  expect(ordered[3]).toHaveAccessibleName(/^Person at .*, and 1 more event here. Play$/);
});

test('on a phone an event picture is a card: the kind, the time to the second and how long it lasted beside it, one button that plays from the start', async () => {
  phoneSizes();
  const { onPlayAt } = scroller([event('a', 20)], 8, 7, { phone: true });
  const [card] = await phoneCards();
  if (!card) throw new Error('no card');
  expect(card.tagName).toBe('BUTTON');
  expect(card.querySelector('button')).toBeNull();
  const words = within(card).getByTestId('event-card-words');
  expect(within(words).getByText('Person')).toBeInTheDocument();
  expect(words.querySelector('[data-kind-icon="person"]')).not.toBeNull();
  // The time to the second, then how long it lasted (30 s here).
  expect(words).toHaveTextContent(/\d:\d\d:\d\d/);
  expect(words).toHaveTextContent('30 s');
  // One camera's view names no camera.
  expect(words).not.toHaveTextContent('Gate');
  // The words say the kind: no badge on the picture, no "+N".
  expect(card.querySelector('[data-kind-badge]')).toBeNull();
  // A tap anywhere on the card plays from the start less the lead-in, as a picture's press does.
  await waitFor(async () => {
    await userEvent.click(within(card).getByText('30 s'));
    expect(onPlayAt).toHaveBeenLastCalledWith(NOW - 20 * MINUTE - 7000);
  });
});

test('on a phone the card the playhead is inside is marked as the current one', async () => {
  phoneSizes();
  const time = new TimeCell();
  // Ten seconds into the event of 20 minutes ago (30 s long).
  const at = NOW - 20 * MINUTE + 10_000;
  time.set(at);
  scroller([event('a', 20), event('b', 40)], 8, 7, { phone: true, playback: { time, at } });
  const cards = await phoneCards();
  expect(cards).toHaveLength(2);
  expect(cards[0]).toHaveAttribute('aria-current', 'true');
  expect(cards[1]).not.toHaveAttribute('aria-current');
});

test('on a phone dense events fold into one card that says how many and of which kinds, and cards never overlap', async () => {
  phoneSizes();
  // Ten pixels a minute and 72 px cards: 20, 21 and 22 minutes ago share one card.
  const { onPlayAt } = scroller(
    [event('a', 22), event('v', 21, { kind: 'vehicle' }), event('c', 20), event('d', 40)],
    8,
    7,
    { phone: true },
  );
  const cards = await phoneCards();
  expect(cards).toHaveLength(2);
  const [fold, alone] = cards;
  if (!fold || !alone) throw new Error('no cards');
  const words = within(fold).getByTestId('event-card-words');
  expect(words).toHaveTextContent('3 events');
  // Its kinds as glyphs, each once.
  expect(
    [...words.querySelectorAll('[data-kind-icon]')].map((one) =>
      one.getAttribute('data-kind-icon'),
    ),
  ).toEqual(['person', 'vehicle']);
  expect(fold).not.toHaveTextContent('+2');
  expect(fold).toHaveAccessibleName(/^3 events, from .*\. Play$/);
  // A card is its picture's height (128 px wide at 16:9): the next starts at least that far down.
  expect(
    Number.parseFloat(alone.style.top) - Number.parseFloat(fold.style.top),
  ).toBeGreaterThanOrEqual(72);
  // A tap plays the earliest of them, from its lead-in.
  await waitFor(async () => {
    await userEvent.click(fold);
    expect(onPlayAt).toHaveBeenLastCalledWith(NOW - 22 * MINUTE - 7000);
  });
});

test("the grid's phone cards say whose camera each event is", async () => {
  phoneSizes();
  const clock = new ZoneClock('UTC');
  const events = [event('a', 20), event('b', 40, { cameraId: 'side' })];
  const placed = placeThumbs(events, { topMs: NOW, zoom: DEFAULT_ZOOM }, 600, 72);
  render(
    <AsAdmin>
      <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
        <StillLoaderContext value={new StillLoader({ fetch: () => new Promise(() => undefined) })}>
          <EventStrip
            placed={placed}
            height={600}
            inset={0}
            cameraName={(id) => (id === 'side' ? 'Side Path' : 'Gate')}
            clock={clock}
            leadInMs={7000}
            onPlay={vi.fn()}
            thumbPx={128}
            cards
            playheadMs={NOW}
          />
        </StillLoaderContext>
      </ApiContext>
    </AsAdmin>,
  );
  const words = screen.getAllByTestId('event-card-words');
  expect(words.map((one) => one.textContent)).toEqual([
    expect.stringContaining('Side Path'),
    expect.stringContaining('Gate'),
  ]);
});
