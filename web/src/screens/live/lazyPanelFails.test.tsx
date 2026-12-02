import { render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../../navigation';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { StillLoader, StillLoaderContext } from '../../search/stills';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets, fakeSourceClass } from '../../video/fakes';
import { Live } from '../Live';

/*
 * The camera's settings panel loads when first opened (LiveCameraSettings.tsx). When it fails, the
 * failure stays in the panel's place: the one-camera view around it keeps playing.
 */

vi.mock('../settings/CameraPanel', () => ({
  CameraPanel: () => {
    throw new Error('the panel broke');
  },
}));

vi.setConfig({ testTimeout: 20_000 });

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

const noPictures = new StillLoader({
  fetch: () => Promise.resolve(new Response(null, { status: 404 })),
});

beforeEach(() => {
  Element.prototype.setPointerCapture = vi.fn();
  Element.prototype.releasePointerCapture = vi.fn();
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

test('camera settings that fail to draw fail in the panel’s place, and the one-camera view stays', async () => {
  window.location.hash = '#/live/gate?settings=overview';
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <AsAdmin me={ADMIN_ME}>
        <StillLoaderContext value={noPictures}>
          <LiveSocketContext value={fakeSockets().create}>
            <LiveRoute />
          </LiveSocketContext>
        </StillLoaderContext>
      </AsAdmin>
    </ApiContext>,
  );

  expect(await screen.findByRole('alert')).toHaveTextContent('This screen stopped working');
  await waitFor(() => {
    expect(document.querySelector('figure[data-device][data-mode="live"]')).toBeInTheDocument();
  });
  const figure = document.querySelector<HTMLElement>('figure[data-device][data-mode="live"]');
  if (!figure) throw new Error('no camera view');
  expect(within(figure).getByRole('button', { name: 'Camera settings' })).toBeInTheDocument();
});
