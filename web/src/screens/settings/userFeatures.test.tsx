import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { featureDefault, featureLevel, reaches } from '../../api/featureAccess';
import { createMockControlPlane } from '../../api/mock';
import facesManifest from '../../modules/faces/manifest.json';
import type { Me } from '../../api/types';
import { UsersSection } from './UsersSection';

/*
 * Permissions layer 1 in the users panel: a Features group with a level per
 * feature, the preset's defaults when a level is picked, and an admin who manages everything.
 */

beforeEach(() => {
  window.location.hash = '#/settings/users';
});

afterEach(() => {
  cleanup();
});

function renderUsers(catalogued?: readonly string[]) {
  const box = createMockControlPlane(Date.now(), catalogued === undefined ? {} : { catalogued });
  const fetch: Fetch = (input, init) => box.fetch(input, init);
  const api = createApiClient({ fetch });
  render(
    <ApiContext value={api}>
      <UsersSection />
    </ApiContext>,
  );
  return { api };
}

async function openRow(user: ReturnType<typeof userEvent.setup>, name: string) {
  const table = await screen.findByRole('table', { name: 'Users' });
  await user.click(await within(table).findByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('form', { name: `User ${name}` });
}

const choice = (form: HTMLElement, feature: string, level: string) =>
  within(within(form).getByRole('radiogroup', { name: feature })).getByRole<HTMLInputElement>(
    'radio',
    { name: level },
  );

test('a view-only user views cases by default, and a level picked is saved', async () => {
  const { api } = renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const features = await within(form).findByRole('group', { name: 'Features' });
  await within(features).findByRole('radiogroup', { name: 'Cases' });
  expect(choice(form, 'Cases', 'View').checked).toBe(true);
  expect(
    within(features).getByText(
      'Their own cases: make them, change them, add clips and notes, share them and delete them.',
    ),
  ).toBeVisible();
  // A module's feature is offered only while its module is on: plates is off in this box.
  expect(within(features).queryByRole('radiogroup', { name: 'Licence plates' })).toBeNull();

  await user.click(choice(form, 'Cases', 'Manage'));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(async () => {
    const ann = (await api.listUsers()).find((each) => each.name === 'Ann');
    expect(ann?.features?.cases).toBe('manage');
  });
});

test('picking a level shows its defaults: live only has no cases, and an admin manages every feature', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await within(form).findByRole('radiogroup', { name: 'Cases' });

  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  expect(choice(form, 'Cases', 'No access').checked).toBe(true);
  expect(within(form).getByText('They do not see it.')).toBeVisible();

  await user.click(within(form).getByRole('radio', { name: 'Full' }));
  const features = within(form).getByRole('group', { name: 'Features' });
  expect(within(features).queryByRole('radiogroup', { name: 'Cases' })).toBeNull();
  expect(within(features).getByText('Admins manage every feature.')).toBeVisible();
});

test('a live-only user has no cases until one is given', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ben');
  await within(form).findByRole('radiogroup', { name: 'Cases' });
  expect(choice(form, 'Cases', 'No access').checked).toBe(true);
});

test('the defaults and levels follow the box: full manages, a custom set with playback views', () => {
  const cases = { defaults: { viewOnly: 'view', liveOnly: 'none' } } as const;
  expect(featureDefault(cases, 'full', [])).toBe('manage');
  expect(featureDefault(cases, 'viewOnly', [])).toBe('view');
  expect(featureDefault(cases, 'liveOnly', ['live'])).toBe('none');
  expect(featureDefault(cases, 'custom', ['live', 'playback'])).toBe('view');
  expect(featureDefault(cases, 'custom', ['live', 'talk'])).toBe('none');

  const me = { isAdmin: false, features: { cases: 'none' } } as unknown as Me;
  expect(featureLevel(me, 'cases')).toBe('none');
  expect(featureLevel({ ...me, isAdmin: true }, 'cases')).toBe('manage');
  expect(featureLevel(null, 'cases')).toBe('none');
  expect(reaches('manage', 'view')).toBe(true);
  expect(reaches('view', 'manage')).toBe(false);
});

test('faces are a feature of their own: a view-only user has none until given, and view is saved', async () => {
  // Only users given faces see named people; admins have them.
  const { api } = renderUsers(facesManifest.models);
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const features = await within(form).findByRole('group', { name: 'Features' });
  await within(features).findByRole('radiogroup', { name: 'Face recognition' });
  expect(choice(form, 'Face recognition', 'No access').checked).toBe(true);

  await user.click(choice(form, 'Face recognition', 'View'));
  expect(
    within(features).getByText(
      'See the people named on their cameras, their pictures and the face lists, and get pushes and e-mails that name a person.',
    ),
  ).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(async () => {
    const ann = (await api.listUsers()).find((each) => each.name === 'Ann');
    expect(ann?.features?.faces).toBe('view');
  });
});
