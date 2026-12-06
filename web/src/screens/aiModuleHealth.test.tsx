import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { isHealth } from '../api/shapes';
import type { Health, HealthAlert } from '../api/types';
import { HealthIndicator } from './HealthIndicator';

/** An AI module's problem: the module it is of is named by its id, as a camera's problem names its camera. */
function aiAlert(kind: string, moduleId: string, name: string): HealthAlert {
  return {
    kind,
    severity: kind === 'ai-module-stuck' ? 'error' : 'warning',
    message: `${name} has worked far more than its usual load for the last 10 minutes.`,
    cameraId: null,
    moduleId,
    since: '2026-12-06T08:00:00.000Z',
  };
}

async function renderHealth(health: Health) {
  const client = {
    ...createApiClient({ fetch: createMockControlPlane().fetch }),
    getHealth: () => Promise.resolve(health),
  };
  const names = new Map((await client.listModules()).map((module) => [module.id, module.name]));
  render(
    <ApiContext value={client}>
      <HealthIndicator />
    </ApiContext>,
  );
  return names;
}

test('two AI modules far over their usual load are two problems, each titled with its module', async () => {
  const user = userEvent.setup();
  const health: Health = {
    status: 'warning',
    alerts: [
      aiAlert('ai-module-over-usual', 'faces', 'Face recognition'),
      aiAlert('ai-module-over-usual', 'plates', 'Licence plates'),
    ],
    storage: null,
  };
  expect(isHealth(health)).toBe(true);
  const names = await renderHealth(health);

  await user.click(await screen.findByRole('button', { name: 'System health: 2 problems' }));
  const panel = await screen.findByRole('region', { name: 'System health' });
  for (const id of ['faces', 'plates']) {
    const name = names.get(id);
    expect(name).toBeDefined();
    expect(
      await within(panel).findByText(`${name}: An AI module works far over its usual load`),
    ).toBeInTheDocument();
  }
});

test('a stuck AI module is titled with its module too', async () => {
  const user = userEvent.setup();
  const names = await renderHealth({
    status: 'error',
    alerts: [aiAlert('ai-module-stuck', 'plates', 'Licence plates')],
    storage: null,
  });

  await user.click(await screen.findByRole('button', { name: /System health/ }));
  const panel = await screen.findByRole('region', { name: 'System health' });
  expect(
    await within(panel).findByText(`${names.get('plates')}: An AI module is stuck`),
  ).toBeInTheDocument();
});
