import { useEffect, useState } from 'react';
import type { ApiClient } from '../api/client';
import { useApi } from '../api/context';
import type { EventClass } from '../api/types';
import { classesOf, classOf } from './eventGroups';
import { isMarkSource } from './eventKinds';

/*
 * The class of each kind the server holds (`events/kinds`), asked once per page and shared by
 * every timeline on it. A kind it has not classed yet (one the socket just brought) takes the
 * fallback: a camera's own vendor topic counts as status, so it draws no mark until the server
 * says it is an alarm, and every kind this app names is an alarm.
 */
const asked = new WeakMap<ApiClient, Promise<ReadonlyMap<string, EventClass>>>();

function classesFor(api: ApiClient): Promise<ReadonlyMap<string, EventClass>> {
  let promise = asked.get(api);
  if (promise === undefined) {
    promise = api.listEventKinds().then(classesOf, () => {
      // Asked again by the next timeline that opens.
      asked.delete(api);
      return new Map<string, EventClass>();
    });
    asked.set(api, promise);
  }
  return promise;
}

/** The classes, asked only while `enabled` (a timeline that draws no marks asks nothing). */
export function useKindClasses(enabled = true): ReadonlyMap<string, EventClass> {
  const api = useApi();
  const [classes, setClasses] = useState<ReadonlyMap<string, EventClass>>(new Map());
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    void classesFor(api).then((found) => {
      if (current) setClasses(found);
    });
    return () => {
      current = false;
    };
  }, [api, enabled]);
  return classes;
}

/** True for an event the timeline draws as a mark: a camera's alarm. Status reports and the server's own events never draw. */
export function drawsMark(
  classes: ReadonlyMap<string, EventClass>,
  event: { source: string; kind: string },
): boolean {
  return isMarkSource(event.source) && classOf(classes, event.source, event.kind) === 'alarm';
}
