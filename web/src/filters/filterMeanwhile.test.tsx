import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createRef, useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterConditions, SavedFilter } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { FilterEditor, newFilterDraft, type FilterEditorHandle } from './FilterEditor';

/*
 * What happens to a filter's draft while something else goes on: a Save on its way, a way out asked
 * for during it, another version saved on another page or by another administrator.
 */

afterEach(() => {
  window.location.hash = '';
});

const objects = (...include: string[]): FilterConditions => ({
  version: 1,
  all: [{ kind: 'label', include, leaveOut: [] }],
});

const server = () => createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
const made = (api: ApiClient) =>
  api.createFilter({ name: 'At night', visibility: 'private', conditions: objects('person') });

/** The server, its next writes waiting until they are told to answer, or to refuse. */
function slowly(api: ApiClient) {
  const waiting: { go: () => void; refuse: () => void }[] = [];
  const wait = <T,>(ask: () => Promise<T>) =>
    new Promise<T>((resolve, reject) => {
      waiting.push({
        go: () => {
          ask().then(resolve, reject);
        },
        refuse: () => {
          reject(new Error('away'));
        },
      });
    });
  const sent = () => waiting.length;
  return {
    api: {
      ...api,
      createFilter: (draft: Parameters<ApiClient['createFilter']>[0]) =>
        wait(() => api.createFilter(draft)),
      updateFilter: (...of: Parameters<ApiClient['updateFilter']>) =>
        wait(() => api.updateFilter(...of)),
      putMyFilterSubscription: (...of: Parameters<ApiClient['putMyFilterSubscription']>) =>
        wait(() => api.putMyFilterSubscription(...of)),
    },
    /** Answers the writes that wait, once the editor has sent one. */
    settle: async (how: 'go' | 'refuse' = 'go') => {
      await waitFor(() => {
        expect(sent()).toBeGreaterThan(0);
      });
      await act(async () => {
        for (const one of waiting.splice(0)) one[how]();
        await Promise.resolve();
      });
    },
    sent,
  };
}

/** Somebody who may make filters of their own, and change no public one. */
const NO_ADMIN = { ...ADMIN_ME, isAdmin: false };

/** The editor as its page shows it: the filter read again after a change. */
function open(api: ApiClient, filter: SavedFilter, me = ADMIN_ME) {
  const handle = createRef<FilterEditorHandle>();
  const onSavedAs = vi.fn();
  let reread: () => Promise<void> = () => Promise.resolve();
  function Page() {
    const [read, setRead] = useState(filter);
    const [deleted, setDeleted] = useState(false);
    // The test reads the filter again, as the page does.
    reread = async () => {
      if (read.id === filter.id && filter.id !== newFilterDraft({ id: 'you' }).id)
        await api.getFilter(filter.id).then(setRead, () => {
          setDeleted(true);
        });
    };
    return (
      <FilterEditor
        ref={handle}
        filter={read}
        deleted={deleted}
        cameras={[{ id: 'gate', name: 'Gate' }]}
        search={{ cameras: [], sources: [], types: [] }}
        onSavedAs={onSavedAs}
        onChanged={() => void reread()}
        onDeleted={vi.fn()}
      />
    );
  }
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <Page />
      </AsAdmin>
    </ApiContext>,
  );
  return {
    user: userEvent.setup(),
    onSavedAs,
    readAgain: () => act(() => reread()),
    /** The page's ×. */
    leave: () => {
      const gone = vi.fn();
      act(() => {
        handle.current?.leave('close', gone);
      });
      return gone;
    },
  };
}

const chip = (name: string) => screen.findByRole('button', { name });
const picked = (name: string) => expect(screen.getByRole('button', { name })).toBePressed();
const save = () => screen.getByRole('button', { name: 'Save' });
const nameField = () => screen.getByRole('textbox', { name: 'Name' });
const question = () => screen.queryByRole('dialog', { name: 'Leave the filter?' });
const CHANGED = /^This filter was changed elsewhere/;
const settled = () => screen.findByRole('switch', { name: 'Notify me' });

test('a newer version that is read leaves my changes as they are, and says so', async () => {
  const api = server();
  const filter = await made(api);
  const { user, readAgain } = open(api, filter);
  await user.click(await chip('Vehicle'));
  await api.updateFilter(filter.id, { name: 'Animals', conditions: objects('animal') });
  await readAgain();

  picked('Vehicle');
  picked('Person');
  expect(screen.getByText(CHANGED)).toBeInTheDocument();
  // The name I did not touch is theirs.
  expect(nameField()).toHaveValue('Animals');

  await user.click(screen.getByRole('button', { name: 'Keep mine' }));
  expect(screen.queryByText(CHANGED)).toBeNull();
  // Mine are kept here; they are written only by Save.
  expect(screen.getByText(/^Your changes are not saved yet/)).toBeInTheDocument();
  picked('Vehicle');
  await user.click(save());
  await waitFor(() => {
    expect(screen.queryByText(/^Your changes are not saved yet/)).toBeNull();
  });
  await waitFor(async () => {
    expect(await api.getFilter(filter.id)).toMatchObject({
      name: 'Animals',
      conditions: objects('person', 'vehicle'),
    });
  });
});

test('the newer version can be taken instead of my changes', async () => {
  const api = server();
  const filter = await made(api);
  const { user, readAgain } = open(api, filter);
  await user.click(await chip('Vehicle'));
  await user.type(nameField(), ', mine');
  await api.updateFilter(filter.id, { name: 'Animals', conditions: objects('animal') });
  await readAgain();
  await user.click(screen.getByRole('button', { name: 'Discard mine, use the new one' }));

  picked('Animal');
  expect(screen.getByRole('button', { name: 'Vehicle' })).not.toBePressed();
  expect(nameField()).toHaveValue('Animals');
  expect(screen.queryByText(CHANGED)).toBeNull();
  expect(screen.queryByRole('button', { name: 'Discard' })).toBeNull();
  expect(save()).toBeDisabled();
});

test('a part I left alone is shown as the newer version has it, and takes the next choice', async () => {
  const api = server();
  const filter = await made(api);
  const { user, readAgain } = open(api, filter);
  await chip('Vehicle');
  await user.type(nameField(), ', mine');
  await api.updateFilter(filter.id, {
    name: 'At night',
    conditions: { version: 1, all: [{ kind: 'label', include: [], leaveOut: ['animal'] }] },
  });
  await readAgain();
  const card = screen.getByRole('region', { name: 'Objects' });
  expect(within(card).getByRole('radio', { name: 'All except' })).toBeChecked();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  await waitFor(async () => {
    expect((await api.getFilter(filter.id)).conditions?.all).toEqual([
      expect.objectContaining({ include: [], leaveOut: ['animal', 'vehicle'] }),
    ]);
  });
});

test('with nothing changed the newer version is shown, without a word', async () => {
  const api = server();
  const filter = await made(api);
  const { readAgain } = open(api, filter);
  await chip('Vehicle');
  await api.updateFilter(filter.id, { name: 'Animals', conditions: objects('animal') });
  await readAgain();
  picked('Animal');
  expect(nameField()).toHaveValue('Animals');
  expect(screen.queryByText(CHANGED)).toBeNull();
});

test('Save tells of a version saved elsewhere before it writes over it, and the next Save does', async () => {
  const api = server();
  const filter = await made(api);
  const { user } = open(api, filter);
  await user.click(await chip('Vehicle'));
  await api.updateFilter(filter.id, { name: 'At night', conditions: objects('animal') });
  await user.click(save());

  expect(await screen.findByText(CHANGED)).toBeInTheDocument();
  expect((await api.getFilter(filter.id)).conditions).toEqual(objects('animal'));
  picked('Vehicle');
  await user.click(save());
  await waitFor(async () => {
    expect((await api.getFilter(filter.id)).conditions).toEqual(objects('person', 'vehicle'));
  });
  expect(screen.queryByText(CHANGED)).toBeNull();
});

test('a version saved elsewhere that is the same as mine needs no word, and is not written again', async () => {
  const api = server();
  const filter = await made(api);
  const { user } = open(api, filter);
  await user.click(await chip('Vehicle'));
  const theirs = await api.updateFilter(filter.id, {
    name: 'At night',
    conditions: objects('vehicle', 'person'),
  });
  await user.click(save());
  await waitFor(() => {
    expect(save()).toBeDisabled();
  });
  expect(screen.queryByText(CHANGED)).toBeNull();
  expect(await api.getFilter(filter.id)).toEqual(theirs);
});

test('what I change while my own Save is on its way stays, and is no change from elsewhere', async () => {
  const api = server();
  const filter = await made(api);
  const slow = slowly(api);
  const { user, readAgain } = open(slow.api, filter);
  await settled();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  await user.click(await chip('Animal'));
  await user.type(nameField(), ', later');
  await slow.settle();

  await waitFor(() => {
    expect(save()).not.toHaveAttribute('aria-busy', 'true');
  });
  await readAgain();
  expect(save()).toBeEnabled();
  picked('Animal');
  expect(nameField()).toHaveValue('At night, later');
  expect(screen.queryByText(CHANGED)).toBeNull();
  expect((await api.getFilter(filter.id)).conditions).toEqual(objects('person', 'vehicle'));
});

test('Notify me turned off again while it is being saved as on is still to be saved', async () => {
  const api = server();
  const filter = await made(api);
  const slow = slowly(api);
  const { user } = open(slow.api, filter);
  const notify = await settled();
  await user.click(notify);
  await user.click(save());
  await user.click(notify);
  await slow.settle();
  await waitFor(() => {
    expect(save()).not.toHaveAttribute('aria-busy', 'true');
  });
  expect(notify).not.toBeChecked();
  expect(save()).toBeEnabled();
  await user.click(save());
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(filter.id)).toBeNull();
  });
});

test('what I change while a new filter is being made keeps its editor, and the next Save makes no second one', async () => {
  const api = server();
  const slow = slowly(api);
  const { user, onSavedAs } = open(slow.api, newFilterDraft({ id: 'you' }));
  await settled();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  await user.click(await chip('Animal'));
  await slow.settle();
  await waitFor(() => {
    expect(save()).toBeEnabled();
  });
  expect(onSavedAs).not.toHaveBeenCalled();
  picked('Animal');

  await user.click(save());
  await slow.settle();
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalledTimes(1);
  });
  const mine = (await api.listFilters()).filters.filter((one) => one.name === 'New filter');
  expect(mine.map((one) => one.conditions)).toEqual([objects('vehicle', 'animal')]);
});

test('Notify me turned off while a new filter is being made is off once it is saved', async () => {
  const api = server();
  const slow = slowly(api);
  const { user } = open(slow.api, newFilterDraft({ id: 'you' }));
  const notify = await settled();
  await user.click(notify);
  await user.click(save());
  await slow.settle();
  // The filter is made; its subscription is on its way.
  await user.click(screen.getByRole('switch', { name: 'Notify me' }));
  await slow.settle();
  await waitFor(() => {
    expect(save()).not.toHaveAttribute('aria-busy', 'true');
  });
  expect(screen.getByRole('switch', { name: 'Notify me' })).not.toBeChecked();
  await user.click(save());
  const mine = (await api.listFilters()).filters.find((one) => one.name === 'New filter');
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(mine?.id ?? '')).toBeNull();
  });
});

test.each(['a filter', 'a new filter'])(
  '%s closed while its Save is on its way closes once it is saved',
  async (what) => {
    const api = server();
    const slow = slowly(api);
    const { user, leave, onSavedAs } = open(
      slow.api,
      what === 'a filter' ? await made(api) : newFilterDraft({ id: 'you' }),
    );
    await settled();
    await user.click(await chip('Vehicle'));
    await user.click(save());
    const gone = leave();
    expect(gone).not.toHaveBeenCalled();
    await slow.settle();
    await waitFor(() => {
      expect(gone).toHaveBeenCalledTimes(1);
    });
    expect(question()).toBeNull();
    // Not opened again as the filter just made.
    expect(onSavedAs).not.toHaveBeenCalled();
  },
);

test('closed while its Save is on its way, a refused one stays and says why', async () => {
  const api = server();
  const slow = slowly(api);
  const { user, leave } = open(slow.api, await made(api));
  await settled();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  const gone = leave();
  await slow.settle('refuse');
  await waitFor(() => {
    expect(question()).toBeNull();
  });
  expect(gone).not.toHaveBeenCalled();
  expect(save()).toHaveAccessibleDescription(/./);
  picked('Vehicle');
});

test('Keep editing takes the closing back', async () => {
  const api = server();
  const slow = slowly(api);
  const { user, leave } = open(slow.api, await made(api));
  await settled();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  const gone = leave();
  await user.click(within(question() as HTMLElement).getByRole('button', { name: 'Keep editing' }));
  await slow.settle();
  await waitFor(() => {
    expect(save()).toBeDisabled();
  });
  expect(gone).not.toHaveBeenCalled();
});

test('changed again after Save was pressed, the question about leaving stays', async () => {
  const api = server();
  const slow = slowly(api);
  const { user, leave } = open(slow.api, await made(api));
  await settled();
  await user.click(await chip('Vehicle'));
  await user.click(save());
  await user.click(await chip('Animal'));
  const gone = leave();
  await slow.settle();
  await waitFor(() => {
    expect(
      within(question() as HTMLElement).getByRole('button', { name: 'Discard changes' }),
    ).toBeEnabled();
  });
  expect(gone).not.toHaveBeenCalled();
});

test.each(['a built-in filter', 'a public filter of an administrator'])(
  'what I changed of %s is asked about when I close it while my notifications are being saved',
  async (what) => {
    const api = server();
    const builtIn = (await api.listFilters()).filters.find((one) => one.builtIn === 'detections');
    const filter =
      what === 'a built-in filter'
        ? (builtIn as SavedFilter)
        : await api.createFilter({
            name: 'At night',
            visibility: 'public',
            conditions: objects('person'),
          });
    const slow = slowly(api);
    const { user, leave } = open(slow.api, filter, NO_ADMIN);
    const notify = await settled();
    await user.click(await chip('Vehicle'));
    await user.click(notify);
    await user.click(save());
    const gone = leave();
    await slow.settle();
    await waitFor(() => {
      expect(save()).not.toHaveAttribute('aria-busy', 'true');
    });
    expect(await api.getMyFilterSubscription(filter.id)).not.toBeNull();

    // Save wrote my notifications alone: the conditions are still only here.
    expect(gone).not.toHaveBeenCalled();
    picked('Vehicle');
    const ask = within(question() as HTMLElement);
    expect(ask.queryByRole('button', { name: 'Save and continue' })).toBeNull();
    await user.click(ask.getByRole('button', { name: 'Discard changes' }));
    expect(gone).toHaveBeenCalledTimes(1);
  },
);

test('a condition ticked and unticked again is not mine: theirs is shown, and Save writes the name alone', async () => {
  const api = server();
  const filter = await made(api);
  const { user, readAgain } = open(api, filter);
  await user.click(await chip('Vehicle'));
  await user.click(await chip('Vehicle'));
  await user.type(nameField(), ', mine');
  await api.updateFilter(filter.id, { name: 'At night', conditions: objects('animal') });
  await readAgain();

  picked('Animal');
  expect(screen.getByRole('button', { name: 'Person' })).not.toBePressed();
  expect(nameField()).toHaveValue('At night, mine');
  await user.click(save());
  await waitFor(async () => {
    expect(await api.getFilter(filter.id)).toMatchObject({
      name: 'At night, mine',
      conditions: objects('animal'),
    });
  });
});

test('with everything put back as it was the newer version is shown, without a word', async () => {
  const api = server();
  const filter = await made(api);
  const { user, readAgain } = open(api, filter);
  await user.click(await chip('Vehicle'));
  await user.click(await chip('Vehicle'));
  await user.type(nameField(), '!{Backspace}');
  await api.updateFilter(filter.id, { name: 'Animals', conditions: objects('animal') });
  await readAgain();
  picked('Animal');
  expect(nameField()).toHaveValue('Animals');
  expect(screen.queryByText(CHANGED)).toBeNull();
  expect(save()).toBeDisabled();
});

test.each(['go', 'refuse'] as const)(
  'a condition put back while it is being saved is mine still (the save: %s)',
  async (how) => {
    const api = server();
    const filter = await made(api);
    const slow = slowly(api);
    const { user } = open(slow.api, filter);
    await settled();
    await user.click(await chip('Vehicle'));
    await user.click(save());
    await user.click(await chip('Vehicle'));
    await slow.settle(how);
    await waitFor(() => {
      expect(save()).not.toHaveAttribute('aria-busy', 'true');
    });
    expect(screen.getByRole('button', { name: 'Vehicle' })).not.toBePressed();
    // Saved with the vehicles, they are to be taken out again; refused, nothing is left to save.
    if (how === 'go') expect(save()).toBeEnabled();
    else expect(save()).toBeDisabled();
  },
);

const NOT_MINE = /^Only an administrator can change this filter now/;

test.each(['read', 'met by Save'])(
  'a filter of mine made public says that it is no longer mine to change, and how my changes are kept (%s)',
  async (how) => {
    const api = server();
    const filter = await made(api);
    const { user, readAgain } = open(api, filter, NO_ADMIN);
    await user.click(await chip('Vehicle'));
    await user.type(nameField(), ', mine');
    await api.updateFilter(filter.id, { name: 'At night', visibility: 'public' });
    if (how === 'read') await readAgain();
    else await user.click(save());

    const line = await screen.findByText(NOT_MINE);
    expect(line).toHaveTextContent('At night, mine');
    expect(screen.queryByRole('button', { name: 'Keep mine' })).toBeNull();
    expect(save()).toBeDisabled();
    picked('Vehicle');

    // The way out is the one button under the words, a phone's too, and takes the name along.
    expect(screen.getByRole('group', { name: 'Save' })).not.toHaveAttribute('data-saving');
    await user.click(screen.getByRole('button', { name: 'Save as copy' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
    expect(within(dialog).getByRole('textbox', { name: 'Name' })).toHaveValue('At night, mine');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(async () => {
      const copies = (await api.listFilters()).filters.filter((one) => one.id !== filter.id);
      expect(copies).toContainEqual(
        expect.objectContaining({
          name: 'At night, mine',
          visibility: 'private',
          conditions: objects('person', 'vehicle'),
        }),
      );
    });
  },
);

test('a copy of a filter starts without a name where I typed none', async () => {
  const api = server();
  const { user } = open(api, await made(api));
  await user.click(await chip('Vehicle'));
  await user.click(screen.getByRole('button', { name: 'Save as copy' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
  expect(within(dialog).getByRole('textbox', { name: 'Name' })).toHaveValue('');
});

const DELETED = /^This filter was deleted elsewhere/;

test.each(['read', 'met by Save'])(
  'a filter deleted elsewhere keeps my changes, says so and offers a copy (%s)',
  async (how) => {
    const api = server();
    const filter = await made(api);
    const { user, readAgain, leave } = open(api, filter);
    await settled();
    await user.click(await chip('Vehicle'));
    await api.deleteFilter(filter.id);
    if (how === 'read') await readAgain();
    else await user.click(save());

    await screen.findByText(DELETED);
    picked('Vehicle');
    expect(save()).toBeDisabled();
    // Nothing is left to delete.
    expect(screen.queryByRole('button', { name: 'Delete filter' })).toBeNull();
    const gone = leave();
    expect(gone).not.toHaveBeenCalled();
    await user.click(
      within(question() as HTMLElement).getByRole('button', { name: 'Keep editing' }),
    );

    expect(screen.getByRole('group', { name: 'Save' })).not.toHaveAttribute('data-saving');
    await user.click(screen.getByRole('button', { name: 'Save as copy' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
    expect(within(dialog).getByRole('textbox', { name: 'Name' })).toHaveValue('At night');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(async () => {
      expect((await api.listFilters()).filters).toContainEqual(
        expect.objectContaining({ name: 'At night', conditions: objects('person', 'vehicle') }),
      );
    });
  },
);
