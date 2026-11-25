import { useEffect, useMemo, useRef } from 'react';
import type { ApiClient } from '../api/client';
import { useReconnected } from '../api/connection';
import { useApi } from '../api/context';
import type { BoxEventModel, RecordingChange } from '../api/types';
import { useEventStream } from './eventChannel';

/**
 * The reads of events, for the views that show them. Only this module asks the API client for
 * events (`getFeed`, `listEvents`, `listEventsPage`, `searchEvents`; ESLint's
 * `no-restricted-properties` holds every other file to it): a view gets these from
 * `useLiveEventQuery`, which also hears the events socket for it.
 */
export interface EventReader {
  /** The feed: Alerts, Detections or All events under one filter (`GET feed`). */
  feed: ApiClient['getFeed'];
  /** One page of events and its cursor (`GET events`). */
  eventsPage: ApiClient['listEventsPage'];
  /** The events of one page, without its cursor (`GET events`). */
  events: ApiClient['listEvents'];
  /** A search over the conditions (`GET search/events`). */
  search: ApiClient['searchEvents'];
}

const readers = new WeakMap<ApiClient, EventReader>();

/**
 * The reads of this API client. A view never takes them from here: `useLiveEventQuery` hands them
 * out with the socket that keeps the view up to date. Tests of plain reading functions may.
 */
export function eventReaderOf(api: ApiClient): EventReader {
  let reader = readers.get(api);
  if (reader === undefined) {
    reader = {
      feed: (show, filter, page) => api.getFeed(show, filter, page),
      eventsPage: (query) => api.listEventsPage(query),
      events: (query) => api.listEvents(query),
      search: (query) => api.searchEvents(query),
    };
    readers.set(api, reader);
  }
  return reader;
}

export interface LiveEventQuery {
  /** Off: no socket is held for the view, and nothing is said to it. */
  enabled: boolean;
  /**
   * An event the server sent while the view is open: a new one, or a change of one it sent
   * before (the same id: its end, its detections, its zone). The view decides whether it is its.
   */
  onEvent?: (event: BoxEventModel) => void;
  /**
   * Events may have been missed: the socket came back after a drop, or the server answers again
   * after it was away. The view reads again what it shows.
   */
  onResync: () => void;
  /** A camera's recording started or stopped. */
  onRecording?: (change: RecordingChange) => void;
}

/**
 * The one way an event view gets its data (after the Dune detection the
 * one camera's timeline did not show): the reads of events (`EventReader`), and the page's one
 * events socket for the API client (`eventChannel.ts`), so an event the server sends while the
 * view is open reaches it without a remount, and every reopen of the socket, or of the server,
 * has it read again what came meanwhile.
 */
export function useLiveEventQuery({
  enabled,
  onEvent,
  onResync,
  onRecording,
}: LiveEventQuery): EventReader {
  const api = useApi();
  const reader = useMemo(() => eventReaderOf(api), [api]);
  const latest = useRef({ enabled, onEvent, onResync, onRecording });
  useEffect(() => {
    latest.current = { enabled, onEvent, onResync, onRecording };
  });
  useEventStream(
    enabled,
    api.eventsSocketUrl(),
    (event) => {
      latest.current.onEvent?.(event);
    },
    () => {
      latest.current.onResync();
    },
    (change) => {
      latest.current.onRecording?.(change);
    },
  );
  useReconnected(() => {
    if (latest.current.enabled) latest.current.onResync();
  });
  return reader;
}
