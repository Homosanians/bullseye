import { useCallback, useContext, useSyncExternalStore } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { ModuleInfo } from '../api/types';

/*
 * The modules of the box (`GET modules`) and whether each is on. A module's screens,
 * menu entries, search filters and settings exist only while it is on; everything that draws one
 * asks here. The list is read once per client and again after a settings save (a module's switch
 * is a setting); only a page that shows a module's models coming asks again and again. Without a client, or when the list cannot be read, no module is on:
 * the app is what it was before modules.
 */

/** Sent after a settings save: the module list is read again, since a switch may have changed. */
export const MODULES_CHANGED = 'bullseye:modules-changed';

/** The switch settings of every module read so far, of any client. */
const switches = new Set<string>();

/** The switches whose unsaved On shows the admin the size of the models it downloads. */
const agreed = new Set<string>();
/** Those of them saved since: their modules' models are downloaded once the server says they are on. */
const toStart = new Set<string>();

/**
 * The admin is shown what saving this switch downloads: a save of it while this holds starts the
 * download. Call the answer when that is no longer on screen. No other save ever starts one.
 */
export function agreeToDownload(path: string): () => void {
  agreed.add(path);
  return () => {
    agreed.delete(path);
  };
}

/** After a settings save of `paths`: when one is a module's switch, the module list is read again. */
export function settingsSaved(paths: Iterable<string>) {
  let changed = false;
  for (const path of paths) {
    if (!switches.has(path)) continue;
    changed = true;
    if (agreed.has(path)) toStart.add(path);
  }
  if (changed) window.dispatchEvent(new Event(MODULES_CHANGED));
}

/** Starts the downloads the admin agreed to by saving, for the modules that save turned on. */
function startAgreed(api: ApiClient, store: Store) {
  for (const module of store.modules) {
    if (!toStart.delete(module.switch)) continue;
    if (module.state !== 'needs_models' || !module.modelDownload || module.modelDownload.running) {
      continue;
    }
    // A refusal is the server's to say: it keeps why, and the read after it brings that.
    const reread = () => {
      read(api, store);
    };
    api.downloadModuleModels(module.id).then(reread, reread);
  }
}

const NONE: readonly ModuleInfo[] = [];

interface Store {
  modules: readonly ModuleInfo[];
  listeners: Set<() => void>;
  /** The read in flight, so two subscribers share one request. */
  reading: Promise<void> | null;
  /** Something changed during that read: its answer may be older than the change, so it is read once more. */
  again: boolean;
  /** True once a read was asked for this client: a later subscriber does not ask again. */
  asked: boolean;
  /** Reads the list again: listens for `MODULES_CHANGED` while anyone subscribes. */
  reread: () => void;
}

const stores = new WeakMap<ApiClient, Store>();

function storeOf(api: ApiClient): Store {
  let store = stores.get(api);
  if (!store) {
    const created: Store = {
      modules: NONE,
      listeners: new Set(),
      reading: null,
      again: false,
      asked: false,
      reread: () => {
        read(api, created);
      },
    };
    store = created;
    stores.set(api, store);
  }
  return store;
}

function read(api: ApiClient, store: Store) {
  store.asked = true;
  if (store.reading) {
    store.again = true;
    return;
  }
  store.reading = api
    .listModules()
    .then(
      (modules) => {
        store.modules = modules;
        for (const module of modules) switches.add(module.switch);
        if (!store.again) startAgreed(api, store);
      },
      // A box that cannot say (an older server, a lost connection) has no module on; the next
      // subscriber asks again.
      () => {
        store.asked = false;
      },
    )
    .finally(() => {
      store.reading = null;
      for (const listener of store.listeners) listener();
      if (store.again) {
        store.again = false;
        read(api, store);
      }
    });
}

function subscribe(api: ApiClient, onChange: () => void) {
  const store = storeOf(api);
  store.listeners.add(onChange);
  if (store.listeners.size === 1) window.addEventListener(MODULES_CHANGED, store.reread);
  if (!store.asked) read(api, store);
  return () => {
    store.listeners.delete(onChange);
    if (store.listeners.size === 0) window.removeEventListener(MODULES_CHANGED, store.reread);
  };
}

const noSubscribe = () => () => undefined;

/** Every module of the box; empty while it is read, and without a client. */
export function useModules(): readonly ModuleInfo[] {
  const api = useContext(ApiContext);
  const subscribeHere = useCallback(
    (onChange: () => void) => (api ? subscribe(api, onChange) : noSubscribe()),
    [api],
  );
  return useSyncExternalStore(subscribeHere, () => (api ? storeOf(api).modules : NONE));
}

/** Whether the module is on: on globally or for any camera, and licensed. */
export function isModuleOn(modules: readonly ModuleInfo[], id: string): boolean {
  // A module on that still needs its models is on: its screens and its models in the library
  // show, so they can be downloaded.
  return modules.some(
    (module) =>
      module.id === id && module.on && (module.state === 'on' || module.state === 'needs_models'),
  );
}

/** The ids of the modules that are on. */
export function modulesOn(modules: readonly ModuleInfo[]): ReadonlySet<string> {
  return new Set(modules.filter((module) => isModuleOn(modules, module.id)).map((m) => m.id));
}

/** Whether the module is on; false while the list is read, and for a module the box does not have. */
export function useModuleOn(id: string): boolean {
  return isModuleOn(useModules(), id);
}

/**
 * Whether the box says the module is off everywhere: it lists the module, and its switch is on
 * nowhere. A module the box does not list (an older box, or the list not read yet), or lists as
 * failed (a failed manifest says nothing of its switch), is not said to be off: a core module's
 * screens stay until the box says so.
 */
export function isReportedOff(modules: readonly ModuleInfo[], id: string): boolean {
  return modules.some((module) => module.id === id && !module.on && module.state !== 'failed');
}
