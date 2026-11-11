import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { PlateList, PlateRead } from '../../api/types';
import { AddToListDialog, ListNameRefused } from '../../components/AddToListDialog';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { InfoTip } from '../../components/InfoTip';
import { SearchField } from '../../components/SearchField';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { KIND_ICONS } from '../../events/EventGlyph';
import { describeError } from '../../screens/errors';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { PlateReadRow } from './PlateReadRow';
import { usePlatesAccess } from './access';
import styles from './plates.module.css';

/** Whether a search has any letter or digit: `?` and `*` alone are no search. */
const searches = (text: string) => /[\p{L}\p{N}]/u.test(text);

/**
 * The Recent reads tab: the newest reads first, a page at a time, and the search by plate text
 * (`?` one character, `*` any run; without either the box also finds reads one character off, and
 * says how each matched). A press on a read plays its moment; an administrator adds it to a list.
 */
export function PlateReads() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { me } = usePermissions();
  // Adding a read to a list changes the list: plates at manage (permissions layer 1).
  const { canManage } = usePlatesAccess();
  const phone = useMediaQuery(PHONE_QUERY);
  const names = useCameraNames(true);
  const [typed, setTyped] = useState('');
  const [text, setText] = useState('');
  const [reads, setReads] = useState<PlateRead[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [more, setMore] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [lists, setLists] = useState<PlateList[]>([]);
  const [adding, setAdding] = useState<PlateRead | null>(null);
  const [round, setRound] = useState(0);

  useEffect(() => {
    let alive = true;
    api.listPlateReads(text === '' ? {} : { text }).then(
      (page) => {
        if (!alive) return;
        setReads(page.items);
        setNext(page.next);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure(describeError(error).title);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, text, round]);

  useEffect(() => {
    if (!canManage) return;
    let alive = true;
    api.listPlateLists().then(
      (found) => {
        if (alive) setLists(found);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, canManage, round]);

  const showMore = useCallback(async () => {
    if (next === null) return;
    setMore(true);
    try {
      const page = await api.listPlateReads(
        text === '' ? { cursor: next } : { text, cursor: next },
      );
      setReads((was) => [...(was ?? []), ...page.items]);
      setNext(page.next);
    } catch (error) {
      setFailure(describeError(error).title);
    } finally {
      setMore(false);
    }
  }, [api, next, text]);

  async function createList(name: string) {
    try {
      const list = await api.createPlateList({ name });
      setLists((was) => [...was, list]);
      return list;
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
    setRound((was) => was + 1);
  }

  return (
    <>
      <div className={styles.toolbar}>
        <form
          role="search"
          className={styles.search}
          onSubmit={(event) => {
            event.preventDefault();
            setText(searches(typed) ? typed.trim() : '');
          }}
        >
          <SearchField
            label={t('plates.search')}
            placeholder={t('plates.searchHint')}
            value={typed}
            onChange={(event) => {
              setTyped(event.target.value);
              if (event.target.value === '') setText('');
            }}
          />
        </form>
        <InfoTip about={t('plates.readsTab')}>{t('plates.kept')}</InfoTip>
      </div>
      {failure !== null && <ErrorAlert>{failure}</ErrorAlert>}
      {reads === null && failure === null && (
        <SkeletonGroup label={t('plates.readsTab')}>
          {[0, 1, 2].map((bone) => (
            <Skeleton key={bone} shape="block" height={56} className={styles.bone} />
          ))}
        </SkeletonGroup>
      )}
      {reads !== null &&
        (reads.length === 0 ? (
          <EmptyState icon={KIND_ICONS.plate}>
            {text === '' ? t('plates.noReads') : t('plates.noMatch', { text })}
          </EmptyState>
        ) : (
          <ul
            className={styles.reads}
            aria-label={t('plates.readsTab')}
            data-phone={phone ? '' : undefined}
          >
            {reads.map((read) => (
              <PlateReadRow
                key={read.id}
                read={read}
                cameraName={names.get(read.camera) ?? read.camera}
                me={me}
                {...(canManage
                  ? {
                      onAddToList: () => {
                        setAdding(read);
                      },
                    }
                  : {})}
              />
            ))}
          </ul>
        ))}
      {next !== null && reads !== null && (
        <Button className={styles.more} busy={more} onClick={() => void showMore()}>
          {t('plates.showMore')}
        </Button>
      )}
      {adding !== null && (
        <AddToListDialog
          subject={adding.text}
          lists={lists}
          onCreateList={createList}
          onAdd={(listId) => addTo(adding, listId)}
          onClose={() => {
            setAdding(null);
          }}
        />
      )}
    </>
  );
}
