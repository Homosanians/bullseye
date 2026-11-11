import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { featureLevel } from '../../api/featureAccess';
import { createMockControlPlane } from '../../api/mock';
import { meets } from '../../api/permissions';
import { PERMISSIONS, type Case, type Me } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { AREAS } from '../areas';
import { Cases } from '../Cases';
import { AddToCaseButton } from './AddToCaseDialog';

/*
 * Permissions layer 1 on the Cases area (a case is an owned document). Cases at
 * view are the user's own: they make and change them, and another user's case does not exist for
 * them. A case shared to view only (layer 2, `canEdit` false) is drawn read-only.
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

function renderAs(me: Me, path: string, readOnly = false) {
  // The mock box signs in as its view-only user unless the app's user is an administrator.
  const mock = createMockControlPlane(Date.now(), me.isAdmin ? {} : { as: 'view' });
  const fetch: Fetch = async (input, init) => {
    const answer = await mock.fetch(input, init);
    if (!readOnly || !answer.ok || !input.includes('cases/shed-break-in')) return answer;
    const body = (await answer.json()) as Case;
    return Response.json({ ...body, canEdit: false, canDelete: false });
  };
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={me}>
        <Cases area={casesArea} path={path} />
      </AsAdmin>
    </ApiContext>,
  );
}

test('a user who views cases has New case, and another user’s case is not listed', async () => {
  renderAs(VIEWER, '');
  expect(await screen.findByRole('button', { name: /New case/ })).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Shed break-in' })).toBeNull();
});

test('another user’s case opens as one that does not exist', async () => {
  renderAs(VIEWER, 'shed-break-in');
  expect(await screen.findByText(/This case was not found/)).toBeInTheDocument();
});

test('a case shared to view only is read: no title field, Delete, status or share link', async () => {
  // The box says canEdit false for such a case (layer 2); here the answer is rewritten to say it.
  renderAs({ ...VIEWER, isAdmin: true, level: 'full', features: {} }, 'shed-break-in', true);
  expect(await screen.findByRole('heading', { name: 'Shed break-in' })).toBeInTheDocument();
  expect(screen.queryByRole('textbox', { name: 'Case title' })).toBeNull();
  expect(screen.queryByRole('button', { name: /Delete case/ })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Mark as closed' })).toBeNull();
  expect(screen.queryByText('Share link')).toBeNull();
});

test('an administrator changes and deletes a case', async () => {
  renderAs({ ...VIEWER, isAdmin: true, level: 'full', features: {} }, 'shed-break-in');
  expect(await screen.findByRole('textbox', { name: 'Case title' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /Delete case/ })).toBeInTheDocument();
});

test('add to case and the Cases area follow the cases feature', () => {
  const opens = (me: Me) =>
    meets(me, casesArea.needs) &&
    (casesArea.feature === undefined || featureLevel(me, casesArea.feature) !== 'none');
  expect(opens(VIEWER)).toBe(true);
  expect(opens({ ...VIEWER, features: { cases: 'none' } })).toBe(false);

  const shown = render(
    <AsAdmin me={VIEWER}>
      <AddToCaseButton cameraId="gate" cameraName="Gate" playheadMs={0} stream="main" />
    </AsAdmin>,
  );
  expect(shown.container).not.toBeEmptyDOMElement();
  shown.unmount();
  const none = render(
    <AsAdmin me={{ ...VIEWER, features: { cases: 'none' } }}>
      <AddToCaseButton cameraId="gate" cameraName="Gate" playheadMs={0} stream="main" />
    </AsAdmin>,
  );
  expect(none.container).toBeEmptyDOMElement();
});
