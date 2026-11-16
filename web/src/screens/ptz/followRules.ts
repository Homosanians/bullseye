/*
 * What this page last learned of each camera's Follow automatically (`GET`/`PUT …/ptz/follow/rule`, admins), for the
 * auto-follow status on Live. One store for the page, as the follow's words (followWords.ts): the camera's Autotrack card
 * writes what it read or saved, so Live's line follows a change made in the camera panel it opens beside the picture,
 * with no polling.
 */
import { useSyncExternalStore } from 'react';
import type { CameraFollowRule } from '../../api/types';

const rules = new Map<string, CameraFollowRule>();
const listeners = new Set<() => void>();
let version = 0;

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

const read = () => version;

/** Keeps what the box said of the camera's Follow automatically. */
export function noteFollowRule(deviceId: string, rule: CameraFollowRule): void {
  rules.set(deviceId, rule);
  version += 1;
  for (const listener of listeners) listener();
}

/** The camera's Follow automatically as last heard; undefined when nothing was. */
export function followRuleOf(deviceId: string): CameraFollowRule | undefined {
  return rules.get(deviceId);
}

/** Forgets a camera's rule, so that the next view of it reads it again (a filter's rules moved or removed its follow rule). */
export function forgetFollowRule(deviceId: string): void {
  if (!rules.delete(deviceId)) return;
  version += 1;
  for (const listener of listeners) listener();
}

/** Forgets every camera's rule (tests). */
export function forgetFollowRules(): void {
  rules.clear();
  version += 1;
  for (const listener of listeners) listener();
}

/** The camera's rule as last heard; draws again at every change. */
export function useFollowRuleOf(deviceId: string): CameraFollowRule | undefined {
  useSyncExternalStore(subscribe, read, read);
  return rules.get(deviceId);
}
