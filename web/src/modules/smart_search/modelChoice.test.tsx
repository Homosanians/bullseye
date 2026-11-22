import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../../screens/Settings';

const route = (input: string) => input.replace(/^api\/v1\//, '');

/** The Intelligence page on the mock with these modules on and these models installed; every write is kept. */
async function renderWith(on: readonly string[], installed: readonly string[]) {
  const box = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box.fetch });
  await api.updateSettings({ values: Object.fromEntries(on.map((path) => [path, true])) });
  for (const name of installed) await api.downloadModel(name);
  // Each read of the library moves a download on; four finish every one.
  for (let read = 0; read < 4; read++) await api.getModelLibrary();
  const writes: string[] = [];
  const fetch: Fetch = (input, init) => {
    if ((init?.method ?? 'GET') !== 'GET') {
      writes.push(
        `${init?.method ?? ''} ${route(input)} ${typeof init?.body === 'string' ? init.body : ''}`,
      );
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Settings path="intelligence" />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes };
}

/** A model's row in the library: the table row whose name cell says it. */
async function card(name: string) {
  const library = await screen.findByRole('region', { name: 'Models' });
  return waitFor(() => {
    const row = within(library)
      .getAllByRole('row')
      .find((each) => within(each).queryByText(name, { exact: true }) !== null);
    if (!row) throw new Error(`no row for ${name}`);
    return row;
  });
}

test('the library lists the models by what they are for: Object detection, then each module under its own name', async () => {
  await renderWith(['analysis.smart_search', 'analysis.plates'], []);
  const library = await screen.findByRole('region', { name: 'Models' });
  await card('siglip2-b16-224-image');
  await card('oim-v9t-384');
  const tables = within(library)
    .getAllByRole('table')
    .map((table) => table.getAttribute('aria-label'));
  expect(tables[0]).toBe('Object detection models');
  expect(tables.slice(1).sort()).toEqual(['Licence plates', 'Smart search']);
  for (const name of tables.slice(1)) {
    expect(within(library).getByRole('heading', { name: name ?? '' })).toBeInTheDocument();
  }
  // Each model is in its own group's list.
  const plates = within(library).getByRole('table', { name: 'Licence plates' });
  expect(within(plates).getByText('oim-v9t-384')).toBeInTheDocument();
  expect(within(plates).queryByText('siglip2-b16-224-image')).toBeNull();
  // A module's own output format is no word of the core's: the line says its version alone.
  expect(plates).not.toHaveTextContent('plate-yolo-e2e');
});

const SMART_SEARCH = [
  'siglip2-b16-224-image',
  'siglip2-b16-224-text',
  'mobileclip2-s0-image',
  'mobileclip2-s0-text',
];

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

/** A set's block in the library: its row, and the bracket that joins its models under its title. */
async function block(title: string) {
  const library = await screen.findByRole('region', { name: 'Models' });
  return waitFor(() => {
    const group = within(library).getByRole('group', { name: title });
    const row = group.closest('tr');
    if (!row) throw new Error(`no row for ${title}`);
    return { row, group };
  });
}

test('a set is one block: its title, a bracket joining its models, one size and one Use this model', async () => {
  await renderWith(['analysis.smart_search'], SMART_SEARCH);

  const used = await block('SigLIP 2 B/16');
  expect(used.row).toHaveTextContent('In use');
  expect(within(used.row).queryByRole('button', { name: 'Use this model' })).toBeNull();
  for (const name of ['siglip2-b16-224-image', 'siglip2-b16-224-text']) {
    expect(within(used.group).getByText(name, { exact: true })).toBeInTheDocument();
  }

  const other = await block('MobileCLIP2-S0');
  expect(other.row).toHaveTextContent('Not in use');
  for (const name of ['mobileclip2-s0-image', 'mobileclip2-s0-text']) {
    expect(within(other.group).getByText(name, { exact: true })).toBeInTheDocument();
  }
  // One button for the set, and its two sizes as one (45.7 MB and 256 MB).
  expect(within(other.row).getAllByRole('button', { name: 'Use this model' })).toHaveLength(1);
  expect(within(other.row).getByRole('button', { name: 'Use this model' })).toBeEnabled();
  expect(other.row).toHaveTextContent('302 MB');
  // A set is one row: its models have no rows of their own.
  const table = within(await screen.findByRole('region', { name: 'Models' })).getByRole('table', {
    name: 'Smart search',
  });
  expect(
    within(table)
      .getAllByRole('row')
      .filter((row) => row.closest('tbody')),
  ).toHaveLength(2);
  expect(await screen.findByRole('region', { name: 'Models' })).not.toHaveTextContent('·');
});

test('a set with a model missing offers to install the missing part, and its Use this model waits, saying why', async () => {
  const user = userEvent.setup();
  const { writes } = await renderWith(
    ['analysis.smart_search'],
    ['siglip2-b16-224-image', 'siglip2-b16-224-text', 'mobileclip2-s0-image'],
  );

  const { row } = await block('MobileCLIP2-S0');
  const use = within(row).getByRole('button', { name: 'Use this model' });
  expect(use).toBeDisabled();
  expect(use).toHaveAccessibleDescription('Install mobileclip2-s0-text to use it.');
  expect(within(row).queryByRole('button', { name: 'Install both' })).toBeNull();
  await user.click(within(row).getByRole('button', { name: 'Install the missing part' }));
  await waitFor(() => {
    expect(writes).toContain('POST intelligence/models/mobileclip2-s0-text/download ');
  });
  expect(writes.some((write) => write.includes('mobileclip2-s0-image/download'))).toBe(false);
});

test('a set with nothing installed installs both its models at one press', async () => {
  const user = userEvent.setup();
  const { writes } = await renderWith(['analysis.smart_search'], []);

  const { row } = await block('SigLIP 2 B/16');
  expect(within(row).getByRole('button', { name: 'Use this model' })).toBeDisabled();
  expect(within(row).getByRole('button', { name: 'Use this model' })).toHaveAccessibleDescription(
    'Install both models to use it.',
  );
  await user.click(within(row).getByRole('button', { name: 'Install both' }));
  await waitFor(() => {
    expect(writes).toContain('POST intelligence/models/siglip2-b16-224-image/download ');
  });
  expect(writes).toContain('POST intelligence/models/siglip2-b16-224-text/download ');
});

test('choosing the fallback writes the module setting once confirmed, and both its models switch together', async () => {
  const user = userEvent.setup();
  const { writes } = await renderWith(['analysis.smart_search'], SMART_SEARCH);

  await user.click(
    within((await block('MobileCLIP2-S0')).row).getByRole('button', { name: 'Use this model' }),
  );
  const dialog = await screen.findByRole('dialog', {
    name: 'Use MobileCLIP2-S0 for Smart search?',
  });
  await waitFor(() => {
    expect(dialog).toHaveTextContent('The image and text models switch together');
  });
  expect(dialog).toHaveTextContent('re-index them from Intelligence');
  expect(writes.some((write) => write.includes('smart_search.model'))).toBe(false);

  await user.click(within(dialog).getByRole('button', { name: 'Use this model' }));
  await waitFor(() => {
    expect(
      writes.some(
        (write) =>
          write.startsWith('PATCH settings') &&
          write.includes('"smart_search.model":"mobileclip2-s0"'),
      ),
    ).toBe(true);
  });
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  await waitFor(async () => {
    expect(await card('mobileclip2-s0-image')).toHaveTextContent('In use');
  });
  expect(await card('mobileclip2-s0-text')).toHaveTextContent('In use');
  expect(await card('siglip2-b16-224-image')).toHaveTextContent('Not in use');
});

/** A model's Remove, in its details (the row's chevron opens them). */
async function removeOf(user: ReturnType<typeof userEvent.setup>, name: string) {
  const row = await card(name);
  // A set's row opens onto each of its models' details, by the set's title; a lone model's by its name.
  const chevron = within(row).getByRole('button', { name: /^Show details for / });
  if (chevron.getAttribute('aria-expanded') !== 'true') await user.click(chevron);
  const details = row.nextElementSibling;
  if (!(details instanceof HTMLElement)) throw new Error(`no details for ${name}`);
  const own = within(details).queryByRole('group', { name });
  return within(own ?? details).getByRole('button', { name: 'Remove' });
}

/** A disabled Remove says why: on its wrapper's tooltip (a disabled button gets no hover) and in its description. */
function expectWhyOff(remove: HTMLElement, why: string) {
  expect(remove).toBeDisabled();
  expect(remove).toHaveAttribute('aria-description', why);
  expect(remove.closest('[title]')).toHaveAttribute('title', why);
}

test("a module's models in use, or used when needed, cannot be removed and say who uses them; a fallback can", async () => {
  // The tests' class names are not scoped: another sheet's `.chevron` takes the pointer away.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  await renderWith(
    ['analysis.smart_search', 'analysis.plates'],
    [...SMART_SEARCH, 'oim-v9t-384', 'fpo-cct-xs-v2', 'easyocr-cyrillic-g2'],
  );

  for (const name of ['siglip2-b16-224-image', 'siglip2-b16-224-text']) {
    expectWhyOff(await removeOf(user, name), 'In use by Smart search. Choose another model first.');
  }
  for (const name of ['oim-v9t-384', 'fpo-cct-xs-v2', 'easyocr-cyrillic-g2']) {
    expectWhyOff(
      await removeOf(user, name),
      'In use by Licence plates. Choose another model first.',
    );
  }
  const fallback = await removeOf(user, 'mobileclip2-s0-text');
  expect(fallback).toBeEnabled();
  expect(fallback).not.toHaveAttribute('aria-description');
});

test("the plates' Cyrillic reader is used when needed, with nothing to choose", async () => {
  await renderWith(['analysis.plates'], ['oim-v9t-384', 'fpo-cct-xs-v2', 'easyocr-cyrillic-g2']);

  expect(await card('oim-v9t-384')).toHaveTextContent('In use');
  expect(await card('fpo-cct-xs-v2')).toHaveTextContent('In use');
  const cyrillic = await card('easyocr-cyrillic-g2');
  expect(cyrillic).toHaveTextContent('Used when needed');
  expect(within(cyrillic).queryByRole('button', { name: 'Use this model' })).toBeNull();
});
