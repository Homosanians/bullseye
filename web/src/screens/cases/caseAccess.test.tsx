import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { featureLevel } from '../../api/featureAccess';
import { createMockControlPlane } from '../../api/mock';
import { meets } from '../../api/permissions';
import { PERMISSIONS, type Me } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { AREAS } from '../areas';
import { Cases } from '../Cases';
import { AddToCaseButton } from './AddToCaseDialog';

/*
 * Permissions layer 1 on the Cases area: a user who views cases reads every
 * case, with no New case, no edits and no Delete; one who manages them changes them; the area is
 * there only for a user who views cases.
 */

afterEach(() => {
  cleanup();
});

const found = AREAS.find((each) => each.id === 'cases');
if (!found) throw new Error('The Cases area is missing');
const casesArea = found;

const VIEWER: Me = {
  id: 'ann',
  name: 'Ann',
  email: null,
  level: 'viewOnly',
  permissions: PERMISSIONS.filter((one) => ['live', 'playback', 'playbackDownload'].includes(one)),
  isAdmin: false,
  mustChangePassword: false,
  features: { cases: 'view' },
};

function renderAs(me: Me, as: 'view' | undefined, path: string) {
  const mock = createMockControlPlane(Date.now(), as === undefined ? {} : { as });
  const fetch: Fetch = (input, init) => mock.fetch(input, init);
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={me}>
        <Cases area={casesArea} path={path} />
      </AsAdmin>
    </ApiContext>,
  );
}

test('a user who views cases reads the list with no New case', async () => {
  renderAs(VIEWER, 'view', '');
  const table = await screen.findByRole('table', { name: 'Cases' });
  expect(within(table).getByRole('link', { name: 'Shed break-in' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /New case/ })).toBeNull();
});

test('a user who views cases reads a case: no title field, notes, Delete, status or share link', async () => {
  renderAs(VIEWER, 'view', 'shed-break-in');
  expect(await screen.findByRole('heading', { name: 'Shed break-in' })).toBeInTheDocument();
  expect(screen.queryByRole('textbox', { name: 'Case title' })).toBeNull();
  expect(screen.queryByRole('textbox', { name: 'Summary' })).toBeNull();
  expect(screen.queryByRole('button', { name: /Delete case/ })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Mark as closed' })).toBeNull();
  expect(screen.queryByRole('button', { name: /^Remove the clip/ })).toBeNull();
  expect(screen.queryByText('Share link')).toBeNull();
  // Download stays: it needs only Export on the cameras.
  expect(screen.getByRole('link', { name: 'Download' })).toBeInTheDocument();
});

test('an administrator changes and deletes a case', async () => {
  renderAs({ ...VIEWER, isAdmin: true, level: 'full', features: {} }, undefined, 'shed-break-in');
  expect(await screen.findByRole('textbox', { name: 'Case title' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /Delete case/ })).toBeInTheDocument();
});

test('add to case and the Cases area follow the cases feature', () => {
  const opens = (me: Me) =>
    meets(me, casesArea.needs) &&
    (casesArea.feature === undefined || featureLevel(me, casesArea.feature) !== 'none');
  expect(opens(VIEWER)).toBe(true);
  expect(opens({ ...VIEWER, features: { cases: 'none' } })).toBe(false);

  const { container } = render(
    <AsAdmin me={VIEWER}>
      <AddToCaseButton cameraId="gate" cameraName="Gate" playheadMs={0} stream="main" />
    </AsAdmin>,
  );
  expect(container).toBeEmptyDOMElement();
});
