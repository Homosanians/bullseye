import { useState, type ReactNode } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { PlateList, PlateRead } from '../../api/types';
import { AddToListDialog, ListNameRefused } from '../../components/AddToListDialog';
import { describeError } from '../../screens/errors';
import { usePlatesAccess } from './access';

/**
 * "Add to list" for a read, wherever a read is shown (the Recent reads list, a search result, the
 * feed): a user with Manage on plates only (`may` false for anyone else, who gets no action;
 * permissions layer 1). `open` reads the
 * lists there are, then shows the shared `AddToListDialog`; `dialog` is where it is drawn. After a
 * read is added, `onAdded` lets the caller read it again (its lists changed).
 */
export function useAddToList(onAdded: (read: PlateRead) => void): {
  may: boolean;
  open: (read: PlateRead) => void;
  dialog: ReactNode;
} {
  const api = useApi();
  const { canManage } = usePlatesAccess();
  const [adding, setAdding] = useState<{ read: PlateRead; lists: PlateList[] } | null>(null);

  function open(read: PlateRead) {
    if (!canManage) return;
    // The lists first, so the dialog opens on the first of them (or a new one when there is none).
    api.listPlateLists().then(
      (lists) => {
        setAdding({ read, lists });
      },
      () => {
        setAdding({ read, lists: [] });
      },
    );
  }

  async function createList(name: string) {
    try {
      return await api.createPlateList({ name });
    } catch (error) {
      const field =
        error instanceof ApiError
          ? error.problem.errors?.find((one) => one.path === 'name')
          : undefined;
      if (field) throw new ListNameRefused(field.message);
      throw new Error(describeError(error).title);
    }
  }

  async function addTo(read: PlateRead, listId: string) {
    try {
      await api.addPlateListMember(listId, { readId: read.id });
    } catch (error) {
      throw new Error(describeError(error).title);
    }
    setAdding(null);
    onAdded(read);
  }

  return {
    may: canManage,
    open,
    dialog:
      adding === null ? null : (
        <AddToListDialog
          subject={adding.read.text}
          lists={adding.lists}
          onCreateList={createList}
          onAdd={(listId) => addTo(adding.read, listId)}
          onClose={() => {
            setAdding(null);
          }}
        />
      ),
  };
}
