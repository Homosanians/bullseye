import { readFileSync } from 'node:fs';
import { expect, test } from './fixtures';

/*
 * 1h Task 16: deleting a person on the Faces screen, in the real bundle against the mock (its made-up
 * "Person A" on "Staff", named by one sighting and suggested by another, and "Person B"). The
 * confirmation says what goes and what stays; afterwards the person is gone from the people, from
 * their list and from every sighting, named or suggested, and everyone else is still there.
 *
 * While the manifest marks faces "Coming later" the screen is not drawn at all, so the
 * spec waits for Tasks 8 and 11 to lift it. The server side of the same walk (every table and
 * folder searched for the person afterwards) is IdentityDeletionEndToEndTests.
 */

const manifest = JSON.parse(
  readFileSync(new URL('../src/modules/faces/manifest.json', import.meta.url), 'utf8'),
) as { comingLater?: boolean };

test.skip(manifest.comingLater === true, 'Faces is "Coming later": the Faces screen is not drawn');

test('deleting a person says what goes and what stays, and leaves no trace of them on the screen', async ({
  page,
}) => {
  await page.goto('./?modules=faces#/faces');
  const person = page.getByRole('heading', { name: 'Person A' });
  await expect(person).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Person B' })).toBeVisible();

  const card = page.locator('section, article').filter({ has: person });
  await card.getByRole('button', { name: 'Delete' }).click();
  const dialog = page.getByRole('dialog', { name: 'Delete Person A' });
  await expect(dialog).toContainText('every sighting that named or suggested them');
  await expect(dialog).toContainText(
    'The recordings and the events stay, with no name or face picture',
  );
  await dialog.getByRole('button', { name: 'Delete' }).click();

  await expect(dialog).toBeHidden();
  await expect(person).toBeHidden();
  await expect(page.getByRole('heading', { name: 'Person B' })).toBeVisible();

  // Off their list: Staff had Person A alone. (Tabs, not a reload: the mock lives in the page.)
  await page.getByRole('tab', { name: 'Lists' }).click();
  await expect(page.getByRole('heading', { name: 'Staff' })).toBeVisible();
  await expect(page.getByText('0 people')).toBeVisible();

  // No sighting names or suggests them any more.
  await page.getByRole('tab', { name: 'Recent sightings' }).click();
  await expect(page.getByRole('tabpanel').getByText('Unknown').first()).toBeVisible();
  await expect(page.getByText('Person A')).toHaveCount(0);
  await expect(page.getByText(/Might be Person A/)).toHaveCount(0);
});
