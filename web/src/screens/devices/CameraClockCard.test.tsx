import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import type { ReactNode } from 'react';
import { describe, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext, useApi } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { settingDefault } from '../../api/settingDefaults';
import { PROBLEM_CLOCK_SYNC_OFF } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { CameraClockCard, CameraSettingsContext } from './CameraClockCard';
import { SaveBar } from '../settings/SectionForm';
import { useSettingsScope } from '../settings/useSettingsScope';

function renderCard(cameraId: string, wrap: (card: ReactNode) => ReactNode = (card) => card) {
  const box = createMockControlPlane(Date.now());
  const calls: string[] = [];
  const fetch = (input: string, init?: RequestInit) => {
    calls.push(`${init?.method ?? 'GET'} ${input}`);
    return box.fetch(input, init);
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>{wrap(<CameraClockCard cameraId={cameraId} />)}</AsAdmin>
    </ApiContext>,
  );
  return { calls, ...view };
}

/** The card for a camera whose clock reads as given, over the mock's answer. */
function renderWithClock(cameraId: string, clock: Record<string, unknown>) {
  const box = createMockControlPlane(Date.now());
  const fetch: typeof box.fetch = async (input, init) => {
    const answer = await box.fetch(input, init);
    if (!input.endsWith(`devices/${cameraId}/clock`)) return answer;
    const body = (await answer.json()) as Record<string, unknown>;
    return new Response(JSON.stringify({ ...body, ...clock }), {
      headers: { 'Content-Type': 'application/json' },
    });
  };
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <CameraClockCard cameraId={cameraId} />
      </AsAdmin>
    </ApiContext>,
  );
}

/** The card with the camera's settings layer, as the camera panel provides it. */
function WithScope({ cameraId, children }: { cameraId: string; children: ReactNode }) {
  const api = useApi();
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(cameraId),
    update: (request) => api.updateCameraSettings(cameraId, request),
    ownPaths: ['clock.sync'],
    inheritedValue: settingDefault,
  });
  return (
    <CameraSettingsContext value={scope.settings ? scope : null}>
      {children}
      {scope.settings && <SaveBar scope={scope} names={new Map()} variant="panel" />}
    </CameraSettingsContext>
  );
}

describe('the clock of a camera', () => {
  test('front_gate says in sync', async () => {
    renderCard('gate');
    expect(await screen.findByText('In sync (+0.3 s)')).toBeInTheDocument();
    expect(screen.getByText('Following the server')).toBeInTheDocument();
    expect(screen.queryByText(/off\. Events from it/)).not.toBeInTheDocument();
  });

  test('yard says 12 point 4 seconds ahead and shows the warning', async () => {
    renderCard('yard');
    expect(await screen.findByText('12.4 s ahead of the server')).toBeInTheDocument();
    expect(
      screen.getByText(
        /This camera.s clock is 12 seconds off\. Events from it may sit in the wrong place\./,
      ),
    ).toBeInTheDocument();
  });

  test('shed shows the refusal and the reason', async () => {
    renderCard('shed');
    expect(
      await screen.findByText(/The camera refused to be set\. The camera refused the new time\./),
    ).toBeInTheDocument();
  });

  test('gantry says clock unknown', async () => {
    renderCard('gantry');
    expect(await screen.findByText('Clock unknown')).toBeInTheDocument();
    expect(screen.getByText('Not managed')).toBeInTheDocument();
  });

  test('Sync now calls the route and the card updates', async () => {
    const user = userEvent.setup();
    const { calls } = renderCard('yard');
    await screen.findByText('12.4 s ahead of the server');
    await user.click(screen.getByRole('button', { name: 'Sync now' }));
    expect(await screen.findByText('In sync (+0.0 s)')).toBeInTheDocument();
    expect(calls).toContain('POST api/v1/devices/yard/clock/sync');
    expect(screen.queryByText(/clock is 12 seconds off/)).not.toBeInTheDocument();
  });

  test('a clock hours out says hours, not a count of seconds', async () => {
    renderWithClock('yard', { offsetMs: -3 * 3600_000 - 125_000 });
    expect(await screen.findByText('3 hours behind the server')).toBeInTheDocument();
    expect(screen.getByText(/This camera.s clock is 3 hours off\./)).toBeInTheDocument();
    expect(screen.queryByText(/loses its time when it restarts/)).not.toBeInTheDocument();
  });

  test('a clock that lost its time says it is not set, the date it reads, and what to do', async () => {
    // The owner's DS-I103 after a restart with no clock battery: 1795305541 s behind.
    const measuredAt = new Date((1795305541 + 42) * 1000).toISOString();
    renderWithClock('yard', { offsetMs: -1795305541_000, measuredAt });
    expect(await screen.findByText('Not set (it reads 1 January 1970)')).toBeInTheDocument();
    const region = screen.getByRole('region', { name: 'Clock' });
    expect(region).toHaveTextContent(
      /This camera.s clock is not set \(it reads 1 January 1970\)\. Events from it may sit in the wrong place\./,
    );
    expect(within(region).getAllByText(/loses its time when it restarts/)).toHaveLength(1);
    expect(region.textContent).not.toMatch(/1795305541/);
    expect(region.textContent).not.toContain('00b7');
  });

  test('a Sync now the camera does not take adds the hint once', async () => {
    const user = userEvent.setup();
    renderCard('shed');
    await screen.findByText(/The camera refused to be set\./);
    expect(screen.queryByText(/loses its time when it restarts/)).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Sync now' }));
    expect(await screen.findByText(/The camera did not take the time\./)).toBeInTheDocument();
    expect(screen.getAllByText(/set an NTP server in the camera.s own web page/)).toHaveLength(1);
  });

  test('Sync now is hidden for a user without edit rights and when the mode is off', async () => {
    const { unmount } = renderCard('gantry');
    await screen.findByText('Clock unknown');
    expect(screen.queryByRole('button', { name: 'Sync now' })).not.toBeInTheDocument();
    unmount();

    const box = createMockControlPlane(Date.now());
    render(
      <ApiContext value={createApiClient({ fetch: box.fetch })}>
        <AsAdmin
          me={{
            id: 'ben',
            name: 'Ben',
            email: null,
            level: 'custom',
            permissions: ['live'],
            isAdmin: false,
            mustChangePassword: false,
          }}
        >
          <CameraClockCard cameraId="yard" />
        </AsAdmin>
      </ApiContext>,
    );
    await screen.findByText('12.4 s ahead of the server');
    expect(screen.queryByRole('button', { name: 'Sync now' })).not.toBeInTheDocument();
  });

  test('the fixed offset line shows only when the camera took a fixed offset', async () => {
    const box = createMockControlPlane(Date.now());
    const fixed: typeof box.fetch = async (input, init) => {
      const answer = await box.fetch(input, init);
      if (!input.endsWith('devices/gate/clock')) return answer;
      const body = (await answer.json()) as Record<string, unknown>;
      return new Response(JSON.stringify({ ...body, zoneTakenAs: 'fixed-offset' }), {
        headers: { 'Content-Type': 'application/json' },
      });
    };
    const line = /took a fixed offset, so a daylight-saving change/;
    const { unmount } = render(
      <ApiContext value={createApiClient({ fetch: fixed })}>
        <AsAdmin>
          <CameraClockCard cameraId="gate" />
        </AsAdmin>
      </ApiContext>,
    );
    expect(await screen.findByText(line)).toBeInTheDocument();
    unmount();
    renderCard('gate');
    await screen.findByText('In sync (+0.3 s)');
    expect(screen.queryByText(line)).not.toBeInTheDocument();
  });

  test('the mode override can be reset to inherited', async () => {
    const user = userEvent.setup();
    renderCard('yard', (card) => <WithScope cameraId="yard">{card}</WithScope>);
    await screen.findByText('12.4 s ahead of the server');
    const group = await screen.findByRole('radiogroup', { name: 'Clock mode' });
    expect(within(group).getByRole('radio', { name: 'Sync from the server' })).toBeChecked();
    await user.click(within(group).getByRole('radio', { name: 'Off' }));
    expect(within(group).getByRole('radio', { name: 'Off' })).toBeChecked();
    await user.click(screen.getByRole('button', { name: /Use the global value for Clock mode/ }));
    await waitFor(() => {
      expect(within(group).getByRole('radio', { name: 'Sync from the server' })).toBeChecked();
    });
  });

  test('a sync the box refuses because the mode is off says so, while an unsaved override to off still shows Sync now', async () => {
    const user = userEvent.setup();
    const box = createMockControlPlane(Date.now());
    const refusing: typeof box.fetch = (input, init) =>
      input.endsWith('/clock/sync')
        ? Promise.resolve(
            new Response(
              JSON.stringify({
                type: PROBLEM_CLOCK_SYNC_OFF,
                title: "This camera's clock is not set by the server",
                status: 409,
              }),
              { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
            ),
          )
        : box.fetch(input, init);
    render(
      <ApiContext value={createApiClient({ fetch: refusing })}>
        <AsAdmin>
          <WithScope cameraId="yard">
            <CameraClockCard cameraId="yard" />
          </WithScope>
        </AsAdmin>
      </ApiContext>,
    );
    await screen.findByText('12.4 s ahead of the server');
    const group = await screen.findByRole('radiogroup', { name: 'Clock mode' });
    await user.click(within(group).getByRole('radio', { name: 'Off' }));
    // Unsaved: the box still follows its old mode, so the button stays.
    await user.click(screen.getByRole('button', { name: 'Sync now' }));
    expect(
      await within(screen.getByRole('region', { name: 'Clock' })).findByRole('alert'),
    ).toHaveTextContent("This camera's clock is not set by the server");
    expect(screen.getByRole('button', { name: 'Sync now' })).toBeEnabled();
    expect(screen.getByText('12.4 s ahead of the server')).toBeInTheDocument();
  });

  test('the card has no accessibility violations', async () => {
    const { container } = renderCard('yard');
    await screen.findByText('12.4 s ahead of the server');
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } });
    expect(result.violations).toEqual([]);
  });
});
