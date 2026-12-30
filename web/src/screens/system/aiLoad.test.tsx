import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { aiLoadOf } from '../../api/mockAiLoad';
import type { AiLoad } from '../../api/types';
import { cssClass } from '../../test/cssClass';
import chartStyles from '../../components/TimeChart.module.css';
import { AiLoadView, stateTone } from './AiLoad';

const NOW = Date.UTC(2026, 10, 15, 12, 0);

function mockClient(): ApiClient {
  return createApiClient({ fetch: createMockControlPlane(NOW).fetch });
}

function renderView(
  data: AiLoad | null,
  layout: 'phone' | 'tablet' | 'wide' = 'wide',
  error: unknown = null,
) {
  return render(
    <ApiContext value={mockClient()}>
      <AiLoadView data={data} error={error} layout={layout} />
    </ApiContext>,
  );
}

const clicker = () => userEvent.setup({ pointerEventsCheck: 0 });

function rowOf(name: string): HTMLElement {
  const table = screen.getByRole('table', { name: 'AI load' });
  return within(table).getByText(name).closest('tr') as HTMLElement;
}

test('every state reads as a dot and a word, idle apart from active at a glance', () => {
  renderView(aiLoadOf(NOW));

  expect(within(rowOf('Detection')).getByText('Active now')).toBeInTheDocument();
  expect(within(rowOf('Licence plates')).getByText('Active now')).toBeInTheDocument();
  expect(within(rowOf('Licence plates')).getByText('far over its usual')).toBeInTheDocument();
  expect(within(rowOf('Faces')).getByText('Stuck')).toBeInTheDocument();
  expect(within(rowOf('Vehicle colours')).getByText('Loaded')).toBeInTheDocument();
  expect(within(rowOf('Sounds')).getByText('Failed')).toBeInTheDocument();
  // The idle row is a module's own, contributed from its folder: the core names none.
  const idle = aiLoadOf(NOW).sources.find((source) => source.state === 'idle');
  if (idle === undefined) throw new Error('no idle row');
  expect(within(rowOf(idle.name)).getByText('Idle')).toBeInTheDocument();

  const tones = Object.fromEntries(
    aiLoadOf(NOW).sources.map((source) => [source.id, stateTone(source)]),
  );
  expect(tones).toEqual({
    detection: 'success',
    reader: 'warning',
    people: 'danger',
    colours: 'info',
    sounds: 'danger',
    [idle.id]: 'neutral',
  });
});

test("a row's figures are in words with their units, and its day is a named picture", () => {
  renderView(aiLoadOf(NOW));
  const detection = rowOf('Detection');
  expect(within(detection).getByText('4.2 s/min')).toBeInTheDocument();
  expect(within(detection).getByText('11.5 frames/s')).toBeInTheDocument();
  expect(within(detection).getByText('96/min')).toBeInTheDocument();
  expect(
    within(detection).getByRole('img', { name: 'Load over the last 24 hours: 13.8 s/min now' }),
  ).toBeInTheDocument();
  expect(within(rowOf('Licence plates')).getByText('0.4 jobs/s')).toBeInTheDocument();
  expect(within(rowOf('Licence plates')).getByText('412 MB')).toBeInTheDocument();
});

test("a module's row opens onto its facts, its own figures and its charts over the day", async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW));

  await user.click(within(rowOf('Licence plates')).getByRole('button', { expanded: false }));

  expect(await screen.findByText('37 jobs')).toBeInTheDocument();
  expect(screen.getByText(/^840 ms typical, 1.?720 ms slowest$/)).toBeInTheDocument();
  // Its own figures: the label is a key of its own catalog, which this box lacks, so the id stands.
  expect(screen.getByText('reads', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.getByText('0.3/s')).toBeInTheDocument();
  expect(screen.getByText('46 ms')).toBeInTheDocument();
  expect(await screen.findByRole('heading', { name: 'CPU and accelerator' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'ocr_ms' })).toBeInTheDocument();
  // Its work on old footage (a re-index), a part of its load: a figure and a chart of its own, never stacked on the load.
  expect(screen.getByText('On old footage', { selector: 'dt' })).toBeInTheDocument();
  expect(screen.getByText('4.6 s/min')).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'On old footage' })).toBeInTheDocument();
});

test('CPU and accelerator are two devices, each read from zero: the one is never piled on the other', async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW));

  await user.click(within(rowOf('Licence plates')).getByRole('button', { expanded: false }));

  const chart = await screen.findByRole('img', { name: /^CPU and accelerator/ });
  expect(chart.closest(`.${cssClass(chartStyles, 'timeChart')}`)).not.toHaveClass(
    cssClass(chartStyles, 'stacked'),
  );
});

test("the detector's row opens onto its cameras and why it skipped frames", async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW));

  await user.click(within(rowOf('Detection')).getByRole('button', { expanded: false }));

  const cameras = await screen.findByRole('table', { name: 'Cameras' });
  const yard = within(cameras).getByText('Yard').closest('tr') as HTMLElement;
  expect(within(yard).getByText('36/min')).toBeInTheDocument();
  expect(within(yard).getByText('60/min')).toBeInTheDocument();
  expect(screen.getByText('Skipped, detector busy', { selector: 'dt' })).toBeInTheDocument();
});

test("the detector's cameras show the two-hit rule's counts a minute, their totals under them", async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW));

  await user.click(within(rowOf('Detection')).getByRole('button', { expanded: false }));

  const cameras = await screen.findByRole('table', { name: 'Cameras' });
  expect(within(cameras).getByRole('columnheader', { name: /Sooner/ })).toBeInTheDocument();
  expect(within(cameras).getByRole('columnheader', { name: /Added/ })).toBeInTheDocument();
  const yard = within(cameras).getByText('Yard').closest('tr') as HTMLElement;
  expect(within(yard).getByText('0.5/min')).toBeInTheDocument();
  expect(within(yard).getByText('41 since start')).toBeInTheDocument();
  expect(within(yard).getByText('0.2/min')).toBeInTheDocument();
  expect(within(yard).getByText('12 since start')).toBeInTheDocument();
});

test('a stuck module says since when', async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW));
  await user.click(within(rowOf('Faces')).getByRole('button', { expanded: false }));
  expect(await screen.findByText(/^Stuck since /)).toBeInTheDocument();
});

test('an AI service that does not answer leaves every figure not measured and says so', () => {
  const away: AiLoad = {
    nowUnixMs: NOW,
    sources: aiLoadOf(NOW).sources.map((source) => ({
      ...source,
      state: null,
      cpuSecondsPerMinute: null,
      acceleratorSecondsPerMinute: null,
      ratePerSecond: null,
      skippedPerMinute: null,
      memoryBytes: null,
      overUsual: false,
    })),
  };
  renderView(away);
  expect(
    screen.getByText('The AI service does not answer; its figures come back when it does.'),
  ).toBeInTheDocument();
  expect(within(rowOf('Detection')).getAllByText('Not measured yet').length).toBeGreaterThan(3);
});

test('on a phone each row is a card whose button opens it', async () => {
  const user = clicker();
  renderView(aiLoadOf(NOW), 'phone');
  expect(screen.queryByRole('table', { name: 'AI load' })).toBeNull();
  const button = screen.getByRole('button', { name: /Licence plates/ });
  expect(button).toHaveAttribute('aria-expanded', 'false');
  await user.click(button);
  expect(button).toHaveAttribute('aria-expanded', 'true');
  expect(await screen.findByText('37 jobs')).toBeInTheDocument();
});

test('a failed ask says so and keeps the rows it had; before the first answer nothing is drawn', () => {
  const { container, unmount } = renderView(null);
  expect(container).toBeEmptyDOMElement();
  unmount();
  renderView(aiLoadOf(NOW), 'wide', new Error('offline'));
  expect(screen.getByRole('alert')).toHaveTextContent(/^The AI load could not be loaded\./);
  expect(rowOf('Detection')).toBeInTheDocument();
});

test('the mock answers admins only, and a row serves its series', async () => {
  const api = mockClient();
  const load = await api.getAiLoad();
  expect(load.sources.map((s) => s.state)).toEqual([
    'active',
    'active',
    'stuck',
    'loaded',
    'failed',
    'idle',
  ]);
  const { series } = await api.getAiLoadSeries('reader');
  expect(series.map((s) => s.key)).toContain('reader.own.reads');
  expect(series.every((s) => s.values.length === 1440)).toBe(true);
  await expect(api.getAiLoadSeries('ghost')).rejects.toThrow();
});
