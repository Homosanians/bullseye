import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import type { ReactNode } from 'react';
import { describe, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext, useApi } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { settingDefault } from '../../api/settingDefaults';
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
    renderCard('front-gate');
    expect(await screen.findByText('In sync (+0.3 s)')).toBeInTheDocument();
    expect(screen.getByText('Following the box')).toBeInTheDocument();
    expect(screen.queryByText(/off\. Events from it/)).not.toBeInTheDocument();
  });

  test('yard says 12 point 4 seconds ahead and shows the warning', async () => {
    renderCard('yard');
    expect(await screen.findByText('12.4 s ahead of the box')).toBeInTheDocument();
    expect(
      screen.getByText(
        /This camera.s clock is 12 s off\. Events from it may sit in the wrong place\./,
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
    await screen.findByText('12.4 s ahead of the box');
    await user.click(screen.getByRole('button', { name: 'Sync now' }));
    expect(await screen.findByText('In sync (+0.0 s)')).toBeInTheDocument();
    expect(calls).toContain('POST api/v1/devices/yard/clock/sync');
    expect(screen.queryByText(/clock is 12 s off/)).not.toBeInTheDocument();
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
    await screen.findByText('12.4 s ahead of the box');
    expect(screen.queryByRole('button', { name: 'Sync now' })).not.toBeInTheDocument();
  });

  test('the fixed offset line shows only when the camera took a fixed offset', async () => {
    const box = createMockControlPlane(Date.now());
    const fixed: typeof box.fetch = async (input, init) => {
      const answer = await box.fetch(input, init);
      if (!input.endsWith('devices/front-gate/clock')) return answer;
      const body = (await answer.json()) as Record<string, unknown>;
      return new Response(JSON.stringify({ ...body, zoneTakenAs: 'fixed-offset' }), {
        headers: { 'Content-Type': 'application/json' },
      });
    };
    const line = /took a fixed offset, so a daylight-saving change/;
    const { unmount } = render(
      <ApiContext value={createApiClient({ fetch: fixed })}>
        <AsAdmin>
          <CameraClockCard cameraId="front-gate" />
        </AsAdmin>
      </ApiContext>,
    );
    expect(await screen.findByText(line)).toBeInTheDocument();
    unmount();
    renderCard('front-gate');
    await screen.findByText('In sync (+0.3 s)');
    expect(screen.queryByText(line)).not.toBeInTheDocument();
  });

  test('the mode override can be reset to inherited', async () => {
    const user = userEvent.setup();
    renderCard('yard', (card) => <WithScope cameraId="yard">{card}</WithScope>);
    await screen.findByText('12.4 s ahead of the box');
    const group = await screen.findByRole('radiogroup', { name: 'Clock mode' });
    expect(within(group).getByRole('radio', { name: 'Sync from the box' })).toBeChecked();
    await user.click(within(group).getByRole('radio', { name: 'Off' }));
    expect(within(group).getByRole('radio', { name: 'Off' })).toBeChecked();
    await user.click(screen.getByRole('button', { name: /Use the global value for Clock mode/ }));
    await waitFor(() => {
      expect(within(group).getByRole('radio', { name: 'Sync from the box' })).toBeChecked();
    });
  });

  test('the card has no accessibility violations', async () => {
    const { container } = renderCard('yard');
    await screen.findByText('12.4 s ahead of the box');
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } });
    expect(result.violations).toEqual([]);
  });
});
