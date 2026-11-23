import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { MOCK_REPLAY_ZONE, mockReplayMessages } from '../../api/mockReplay';
import type { ReplayValues, Zone } from '../../api/types';
import { decodeCells } from './overlayLayout';
import { ReplayLayerChips } from './ReplayLayerChips';
import { ReplayOverlay } from './ReplayOverlay';
import { DEFAULT_REPLAY_LAYERS } from './replayLayers';
import { ReplayTrace } from './replayTrace';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const VALUES: ReplayValues = {
  minScore: 0.5,
  minBoxHeight: 3,
  motionSensitivity: 50,
  rateFps: 5,
  labels: ['person', 'vehicle'],
  keepWeak: true,
};

/** The mock's canned trace, whole. */
function mockTrace(): ReplayTrace {
  const trace = new ReplayTrace('sub', 120);
  for (const message of mockReplayMessages('replay-1', T0, VALUES)) {
    if (message.records) trace.add(message.records, message.reachedMs);
  }
  return trace;
}

const ZONES: Pick<Zone, 'id' | 'name' | 'kind' | 'points' | 'color'>[] = [
  {
    id: MOCK_REPLAY_ZONE,
    name: 'Dune',
    kind: 'zone',
    points: [
      { x: 0.3, y: 0.2 },
      { x: 0.8, y: 0.2 },
      { x: 0.8, y: 0.9 },
      { x: 0.3, y: 0.9 },
    ],
    color: 'status-warning',
  },
];

/** 5 s in: track 1 walks through the zone, the parked vehicle, the animal and the package are dropped, a weak person starts. */
function frameAtFive(trace = mockTrace()) {
  return trace.at(T0 + 5_000, 'sub');
}

test("kept boxes draw in their label's line and dropped boxes dashed and muted", () => {
  const trace = mockTrace();
  render(
    <ReplayOverlay
      frame={frameAtFive(trace)}
      layers={DEFAULT_REPLAY_LAYERS}
      zones={ZONES}
      tracks={trace.series().tracks}
    />,
  );
  const kept = document.querySelectorAll('[data-box="kept"]');
  expect(kept).toHaveLength(1);
  const person = kept[0] as HTMLElement;
  expect(person).toHaveAttribute('data-line', 'solid');
  // Its label and score on its line, in words.
  expect(person).toHaveTextContent('Person 0.65');
  // Its track's number, confirmed and reported by now.
  expect(within(person).getByText('Track 1')).toBeInTheDocument();
  expect(person.querySelector('[data-mark="confirmed"]')).not.toBeNull();
  expect(person.querySelector('[data-mark="reported"]')).not.toBeNull();

  // The parked vehicle, the animal, the package, and the weak person as the camera's tracker saw it.
  const dropped = [...document.querySelectorAll('[data-box="dropped"]')];
  expect(dropped).toHaveLength(4);
  for (const box of dropped) {
    expect(box).toHaveAttribute('data-line', 'dashed');
    // Muted, but its label and score written on its line as on a kept box; its reason is its tip,
    // on hover or a tap.
    const tag = box.querySelector('[data-tag]');
    expect(tag).toHaveAttribute('data-tag', 'muted');
    // Said once: the box's button names it to a screen reader, so the tag is hidden from one.
    expect(tag).toHaveAttribute('aria-hidden', 'true');
    expect(box.querySelector('[role="tooltip"]')).not.toHaveAttribute('data-open');
  }
  // Their words on screen, not only on hover.
  expect(dropped.map((box) => box.querySelector('[data-tag]')?.textContent).sort()).toEqual([
    'Animal 0.66',
    'Package 0.71',
    'Person 0.30',
    'Vehicle 0.82',
  ]);
  // Never a raw code on screen.
  expect(document.body.textContent).not.toMatch(/_/);
});

test("a dropped box's reason shows on hover and on tap", async () => {
  const user = userEvent.setup();
  render(<ReplayOverlay frame={frameAtFive()} layers={DEFAULT_REPLAY_LAYERS} zones={ZONES} />);
  // The name says the box, the description its reason: read once each.
  const parcel = screen.getByRole('button', { name: 'Package 0.71' });
  expect(parcel).toHaveAccessibleDescription('A label this camera does not look for');

  await user.hover(parcel);
  expect(screen.getByText('A label this camera does not look for')).toHaveAttribute('data-open');
  await user.unhover(parcel);
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(screen.getByText('A label this camera does not look for')).not.toHaveAttribute(
    'data-open',
  );

  const small = screen.getByRole('button', { name: 'Animal 0.66' });
  await user.pointer({ keys: '[TouchA]', target: small });
  expect(screen.getByText('Smaller than Smallest object')).toHaveAttribute('data-open');
});

test('weak boxes are hidden until their layer is on', () => {
  const trace = mockTrace();
  const frame = frameAtFive(trace);
  const { rerender } = render(
    <ReplayOverlay frame={frame} layers={DEFAULT_REPLAY_LAYERS} zones={ZONES} />,
  );
  expect(DEFAULT_REPLAY_LAYERS.weak).toBe(false);
  expect(document.querySelector('[data-box="weak"]')).toBeNull();
  // Off, the camera tracker's verdict on it stays: dashed, under Least score.
  expect(screen.getByRole('button', { name: 'Person 0.30' })).toHaveAccessibleDescription(
    'Under Least score, so it can only extend a track: none was there',
  );

  rerender(
    <ReplayOverlay frame={frame} layers={{ ...DEFAULT_REPLAY_LAYERS, weak: true }} zones={ZONES} />,
  );
  const weak = document.querySelector('[data-box="weak"]');
  expect(weak).not.toBeNull();
  expect(weak).toHaveAttribute('data-line', 'dotted');
  // Its label and score on its line, muted, not only on hover.
  expect(weak?.querySelector('[data-tag="muted"]')).toHaveTextContent('Person 0.30');
  // On, the weak tracker's verdict replaces its twin: one box, not two.
  const person = screen.getAllByRole('button', { name: 'Person 0.30' });
  expect(person).toHaveLength(1);
  expect(person[0]).toHaveAccessibleDescription('Started a new track');

  // Each other layer goes with its toggle too.
  rerender(
    <ReplayOverlay
      frame={frame}
      layers={{
        motion: false,
        detector: false,
        dropped: false,
        weak: false,
        tracks: false,
        zones: false,
      }}
      zones={ZONES}
    />,
  );
  expect(document.querySelector('[data-box]')).toBeNull();
  expect(document.querySelector('[data-cell]')).toBeNull();
  expect(document.querySelector('[data-zone]')).toBeNull();
});

test('zones draw as outlines with their names, never their ids', () => {
  render(<ReplayOverlay frame={frameAtFive()} layers={DEFAULT_REPLAY_LAYERS} zones={ZONES} />);
  const outline = document.querySelector('[data-zone] polygon');
  expect(outline).not.toBeNull();
  expect(outline).toHaveAttribute('points', '0.3,0.2 0.8,0.2 0.8,0.9 0.3,0.9');
  expect(screen.getByText('Dune')).toBeInTheDocument();
  expect(document.body.textContent).not.toContain(MOCK_REPLAY_ZONE);
});

test('motion draws as a light heat area from the cells', () => {
  const frame = frameAtFive();
  const cells = decodeCells(frame?.motion?.cells);
  // The mock's block of cells around column 8: three columns by five rows.
  expect(cells).toHaveLength(15);
  expect(cells[0]).toEqual({ column: 7, row: 3 });
  render(<ReplayOverlay frame={frame} layers={DEFAULT_REPLAY_LAYERS} zones={ZONES} />);
  const drawn = [...document.querySelectorAll<HTMLElement>('[data-cell]')];
  expect(drawn).toHaveLength(15);
  // Each cell at its place on the 16 by 9 grid.
  expect(drawn[0]?.style.gridColumn).toBe('8');
  expect(drawn[0]?.style.gridRow).toBe('4');

  // A frame without a motion sample draws no heat.
  const between = render(
    <ReplayOverlay
      frame={mockTrace().at(T0 + 5_100, 'sub')}
      layers={DEFAULT_REPLAY_LAYERS}
      zones={ZONES}
    />,
  );
  expect(between.container.querySelectorAll('[data-cell]')).toHaveLength(0);
});

test('no frame draws nothing', () => {
  render(<ReplayOverlay frame={null} layers={DEFAULT_REPLAY_LAYERS} zones={ZONES} />);
  expect(document.querySelector('[data-box]')).toBeNull();
  // The zones are the camera's, not the frame's: they stay.
  expect(screen.getByText('Dune')).toBeInTheDocument();
});

test('each layer has its chip, weak detections off by default', async () => {
  const user = userEvent.setup();
  let layers = DEFAULT_REPLAY_LAYERS;
  render(
    <ReplayLayerChips
      layers={layers}
      onChange={(next) => {
        layers = next;
      }}
    />,
  );
  const group = screen.getByRole('group', { name: 'Layers over the picture' });
  expect(
    within(group)
      .getAllByRole('button')
      .map((chip) => chip.textContent),
  ).toEqual(['Motion', 'Detector', 'Dropped', 'Weak detections', 'Tracks', 'Zones']);
  expect(screen.getByRole('button', { name: 'Weak detections' })).toHaveAttribute(
    'aria-pressed',
    'false',
  );
  expect(screen.getByRole('button', { name: 'Zones' })).toHaveAttribute('aria-pressed', 'true');
  await user.click(screen.getByRole('button', { name: 'Weak detections' }));
  expect(layers.weak).toBe(true);
});

test('a privacy mask is blacked out over everything, whatever layers are on, and never outlined or named', () => {
  const mask = {
    id: 'mask-window',
    name: 'Window',
    kind: 'privacy_mask' as const,
    points: [
      { x: 0.1, y: 0.1 },
      { x: 0.2, y: 0.1 },
      { x: 0.2, y: 0.2 },
    ],
    color: 'series-2',
  };
  const { container } = render(
    <ReplayOverlay
      frame={frameAtFive()}
      layers={{ ...DEFAULT_REPLAY_LAYERS, zones: false }}
      zones={[...ZONES, mask]}
    />,
  );
  expect(screen.getByTestId('replay-privacy').querySelectorAll('polygon')).toHaveLength(1);
  expect(container.querySelector('[data-kind="privacy_mask"]')).toBeNull();
  expect(screen.queryByText('Window')).toBeNull();
});

test('a privacy mask stays over every box and its words, kept, dropped and weak', () => {
  const mask = {
    id: 'mask-window',
    name: 'Window',
    kind: 'privacy_mask' as const,
    points: [
      { x: 0.1, y: 0.1 },
      { x: 0.2, y: 0.1 },
      { x: 0.2, y: 0.2 },
    ],
    color: 'series-2',
  };
  const trace = mockTrace();
  render(
    <ReplayOverlay
      frame={frameAtFive(trace)}
      layers={{ ...DEFAULT_REPLAY_LAYERS, weak: true }}
      zones={[...ZONES, mask]}
      tracks={trace.series().tracks}
    />,
  );
  const privacy = screen.getByTestId('replay-privacy');
  const layer = (element: Element) => {
    const z = Number.parseInt(getComputedStyle(element).zIndex, 10);
    return Number.isNaN(z) ? 0 : z;
  };
  const tags = [...document.querySelectorAll('[data-tag]')];
  expect(tags.map((tag) => tag.getAttribute('data-tag')).sort()).toEqual([
    'kept',
    'muted',
    'muted',
    'muted',
    'muted',
  ]);
  for (const tag of tags) {
    // Over it in the stacking order, or level with it and after it in the page.
    const over =
      layer(privacy) > layer(tag) ||
      (layer(privacy) === layer(tag) &&
        Boolean(tag.compareDocumentPosition(privacy) & Node.DOCUMENT_POSITION_FOLLOWING));
    expect(over, tag.textContent).toBe(true);
  }
});
