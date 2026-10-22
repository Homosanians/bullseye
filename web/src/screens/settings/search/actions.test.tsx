import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, describe, expect, test } from 'vitest';
import { createApiClient } from '../../../api/client';
import { ApiContext } from '../../../api/context';
import { createMockControlPlane } from '../../../api/mock';
import { Settings } from '../../Settings';
import { matchActions } from './actions';
import { parseQuery } from './match';

const found = (text: string) => matchActions(parseQuery(text)).map((action) => action.label);

describe('the camera settings the search leads to', () => {
  test.each([
    ['streams', 'Streams'],
    ['resolution', 'Resolution'],
    ['frame rate', 'Frame rate'],
    ['fps', 'Frame rate'],
    ['bitrate', 'Bitrate'],
    ['keyframe interval', 'Keyframe interval'],
    ['gop', 'Keyframe interval'],
    ['codec', 'Streams'],
  ])('"%s" finds %s', (text, label) => {
    expect(found(text)).toContain(label);
  });

  test('words of the global settings find none of them', () => {
    expect(found('disk')).toEqual([]);
    expect(found('retention')).toEqual([]);
    expect(found('')).toEqual([]);
  });

  test('every word has to match', () => {
    expect(found('frame rate bitrate')).toEqual([]);
  });
});

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/general';
});

test('a search for a stream setting lists it, and choosing it opens the cameras page', async () => {
  const user = userEvent.setup();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <Routed />
    </ApiContext>,
  );
  await screen.findByRole('form', { name: 'General' });

  await user.type(screen.getByRole('searchbox', { name: 'Search settings' }), 'frame rate');
  const list = await screen.findByRole('list', { name: 'Camera settings found' });
  await user.click(within(list).getByRole('link', { name: /Cameras › Frame rate/ }));

  expect(window.location.hash).toBe('#/settings/cameras');
});
