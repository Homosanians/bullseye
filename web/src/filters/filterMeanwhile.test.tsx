import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createRef, useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterConditions, SavedFilter } from '../api/types';
import { AsAdmin } from '../test/asAdmin';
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

/** The editor as its page shows it: the filter read again after a change. */
function open(api: ApiClient, filter: SavedFilter) {
  const handle = createRef<FilterEditorHandle>();
  const onSavedAs = vi.fn();
  let reread: () => Promise<void> = () => Promise.resolve();
  function Page() {
    const [read, setRead] = useState(filter);
    // The test reads the filter again, as the page does.
    reread = async () => {
      if (read.id === filter.id && filter.id !== newFilterDraft({ id: 'you' }).id)
        setRead(await api.getFilter(filter.id));
    };
    return (
      <FilterEditor
        ref={handle}
        filter={read}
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
      <AsAdmin>
        <Page />
      </AsAdmin>
    </ApiContext>,
  );
  return {
    user: userEvent.setup(),
    onSavedAs,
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
const question = () => screen.queryByRole('dialog', { name: 'Leave the filter?' });
const settled = () => screen.findByRole('switch', { name: 'Notify me' });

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
