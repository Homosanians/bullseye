import { expect, test } from './fixtures';

/*
 * Deleting a person on the Faces screen, in the real bundle against the mock (its made-up
 * "Person A" on "Staff", named by one sighting and suggested by another, and "Person B"). The
 * confirmation says what goes and what stays; afterwards the person is gone from the people, from
 * their list and from every sighting, named or suggested, and everyone else is still there.
 *
 * The Faces screen is drawn now that faces is no longer "Coming later" (2026-11-28). The server side
 * of the same walk (every table and
 * folder searched for the person afterwards) is IdentityDeletionEndToEndTests.
 */

test('deleting a person says what goes and what stays, and leaves no trace of them on the screen', async ({
  page,
}) => {
  await page.goto('./?modules=faces#/faces');
  const people = page.getByRole('list', { name: 'People' });
  const person = people.getByRole('button', { name: /^Person A/ });
  await expect(person).toBeVisible();
  await expect(people.getByRole('button', { name: /^Person B/ })).toBeVisible();

  await person.click();
  const card = page.getByRole('region', { name: 'Person A', exact: true });
  await card.getByRole('button', { name: 'Delete' }).click();
  const dialog = page.getByRole('dialog', { name: 'Delete Person A' });
  await expect(dialog).toContainText('every sighting that named or suggested them');
  await expect(dialog).toContainText(
    'The recordings and the events stay, with no name or face picture',
  );
  await dialog.getByRole('button', { name: 'Delete' }).click();

  await expect(dialog).toBeHidden();
  await expect(person).toBeHidden();
  await expect(card).toHaveCount(0);
  await expect(people.getByRole('button', { name: /^Person B/ })).toBeVisible();

  // Off their list: Staff had Person A alone. (Tabs, not a reload: the mock lives in the page.)
  await page.getByRole('tab', { name: 'Lists' }).click();
  await expect(page.getByRole('heading', { name: 'Staff' })).toBeVisible();
  await expect(page.getByText('No one on this list yet')).toBeVisible();

  // No sighting names or suggests them any more.
  await page.getByRole('tab', { name: 'Recent sightings' }).click();
  await expect(page.getByRole('tabpanel').getByText('Unknown').first()).toBeVisible();
  await expect(page.getByText('Person A')).toHaveCount(0);
  await expect(page.getByText(/Might be Person A/)).toHaveCount(0);
});
