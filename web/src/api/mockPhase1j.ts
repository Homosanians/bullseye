/*
 * The mock's Phase 1j routes: live views and the order of All cameras. Kept apart from mock.ts as
 * mockPhase1b.ts is. It serves the six routes from memory, over the cameras and users of the
 * existing mock, with the rules of the plan's D6 to D10. A view saved here stays until the page
 * reloads (the mock has no storage).
 *
 * The scope is the 1b mock's own `mayWatch`, passed in; there is no copy of it here. A camera the
 * caller may not watch is `null` in a fixed view and left out of an automatic one, exactly as the
 * server answers, and a save that names one answers as one that does not exist.
 *
 * The seed (all made up):
 * - `you` (the admin) has two private views, "Front" and "Rotate", and owns the shared "Outside";
 * - `ann` has one private view, and sees "Outside" whole;
 * - `ben` (`?as=live`) sees "Outside" with only the camera he may watch;
 * - the order of All cameras for `you` starts with `yard`, `gate`.
 */
import {
  LIVE_VIEW_CYCLE_DEFAULT_S,
  LIVE_VIEW_CYCLE_MAX_S,
  LIVE_VIEW_CYCLE_MIN_S,
  LIVE_VIEW_MAX_PAGES,
  LIVE_VIEW_MAX_SLOTS,
  LIVE_VIEW_NAME_MAX,
  LIVE_VIEW_PRESETS,
  LIVE_VIEWS_PRIVATE_MAX,
  LIVE_VIEWS_SHARED_MAX,
  PHASE_1J_ROUTES,
  PROBLEM_FORBIDDEN,
  PROBLEM_LIVE_VIEW_CHANGED,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type ApiRoutes,
  type FieldError,
  type LiveView,
  type LiveViewLayout,
  type LiveViewPreset,
  type Me,
  type ProblemDetails,
  type SaveLiveViewRequest,
} from './types';

export type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export type Phase1jHandlers = {
  [Key in (typeof PHASE_1J_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

const ok = <Body>(status: 200 | 201, body: Body): Answer<Body> => ({ kind: 'ok', status, body });
const noContent: Answer<undefined> = { kind: 'ok', status: 204, body: undefined };
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some fields are not valid', { type: PROBLEM_VALIDATION, errors });
const notFound = () => problem(404, 'Not found', { type: PROBLEM_NOT_FOUND });
const forbidden = () => problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
const changed = () =>
  problem(409, 'This view was changed on another device.', { type: PROBLEM_LIVE_VIEW_CHANGED });

export interface Phase1jEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** The ids of the cameras of the box, in the order `GET devices` lists them. */
  cameraIds(): string[];
  /** The 1b mock's own rule: whether the signed-in user may watch the camera live. */
  mayWatch(cameraId: string): boolean;
  /** The signed-in user. */
  me(): Me;
  /** The name of a user, for the owner of a shared view; null when there is none. */
  userName(userId: string): string | null;
}

export interface Phase1j {
  handlers: Phase1jHandlers;
}

interface StoredView {
  id: string;
  name: string;
  shared: boolean;
  /** The user who made it (for a private view, the only one who sees it). */
  ownerId: string;
  layout: LiveViewLayout;
  /** As stored: every camera, whoever looks. */
  slots: (string | null)[];
  cycle: { on: boolean; seconds: number };
  revision: number;
  updatedAt: string;
}

/** The slots of a preset, from its name: `CxR` is C × R, `1+N` is N + 1. */
function slotsOfPreset(preset: LiveViewPreset): number {
  if (preset.includes('+')) return Number(preset.split('+')[1]) + 1;
  const [columns = 0, rows = 0] = preset.split('x').map(Number);
  return columns * rows;
}

const isCanonicalCameraId = (value: string) => /^[a-z0-9][a-z0-9-]*$/.test(value);
const sameName = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
const byName = (a: StoredView, b: StoredView) => a.name.localeCompare(b.name);

export function createMockPhase1j(env: Phase1jEnv): Phase1j {
  const updatedAt = new Date(env.now).toISOString();
  let sequence = 0x100;
  const nextId = () => (++sequence).toString(16).padStart(32, '0');
  const seed = (
    id: number,
    ownerId: string,
    shared: boolean,
    name: string,
    layout: LiveViewLayout,
    slots: (string | null)[],
    cycle: { on: boolean; seconds: number } = { on: false, seconds: LIVE_VIEW_CYCLE_DEFAULT_S },
  ): StoredView => ({
    id: id.toString(16).padStart(32, '0'),
    name,
    shared,
    ownerId,
    layout,
    slots,
    cycle,
    revision: 1,
    updatedAt,
  });

  const outside: (string | null)[] = Array.from({ length: 12 }, () => null);
  outside[0] = 'gantry';
  outside[1] = 'gate';
  outside[7] = 'yard';
  const views: StoredView[] = [
    seed(1, 'you', false, 'Front', { kind: 'fixed', preset: '2x2', pages: 1 }, [
      'gate',
      null,
      'yard',
      null,
    ]),
    seed(2, 'you', false, 'Rotate', { kind: 'auto' }, env.cameraIds(), { on: true, seconds: 5 }),
    seed(3, 'you', true, 'Outside', { kind: 'fixed', preset: '1+5', pages: 2 }, outside),
    seed(4, 'ann', false, 'Hall and porch', { kind: 'fixed', preset: '2x1', pages: 1 }, [
      'hall',
      'porch',
    ]),
  ];
  /** Each user's own order of All cameras, as saved. */
  const orders = new Map<string, string[]>([['you', ['yard', 'gate']]]);

  const knownCamera = (cameraId: string) =>
    isCanonicalCameraId(cameraId) && env.cameraIds().includes(cameraId);
  /** A camera the caller may name in a save: it exists and they may watch it (D8). */
  const nameable = (cameraId: string) => knownCamera(cameraId) && env.mayWatch(cameraId);

  const readable = (view: StoredView) => view.shared || view.ownerId === env.me().id;

  /** The view as the caller may see it (D6): a hidden camera is `null`, or left out of an automatic view. */
  const asSeen = (view: StoredView): LiveView => {
    const me = env.me();
    const seen = view.slots.map((slot) => (slot !== null && env.mayWatch(slot) ? slot : null));
    return {
      id: view.id,
      name: view.name,
      shared: view.shared,
      mine: !view.shared && view.ownerId === me.id,
      ownerName: view.shared && view.ownerId !== me.id ? env.userName(view.ownerId) : null,
      mayEdit: view.shared ? me.isAdmin : view.ownerId === me.id,
      layout: view.layout,
      slots: view.layout.kind === 'auto' ? seen.filter((slot) => slot !== null) : seen,
      cycle: { ...view.cycle },
      revision: view.revision,
      updatedAt: view.updatedAt,
    };
  };

  const privateCount = () =>
    views.filter((view) => !view.shared && view.ownerId === env.me().id).length;
  const sharedCount = () => views.filter((view) => view.shared).length;

  /** The order of All cameras: the saved ids the caller may watch, then the rest in the box's order. */
  const orderOfAll = (): string[] => {
    const saved = (orders.get(env.me().id) ?? []).filter(nameable);
    const rest = env.cameraIds().filter((id) => env.mayWatch(id) && !saved.includes(id));
    return [...saved, ...rest];
  };

  /** Every refusal of a save is a 422 on a field (D8 and the contract's list). */
  function validate(request: SaveLiveViewRequest, exceptId: string | null): FieldError[] {
    const errors: FieldError[] = [];
    const add = (path: string, message: string) => errors.push({ path, message });
    const name = typeof request.name === 'string' ? request.name.trim() : '';
    if (name.length < 1 || name.length > LIVE_VIEW_NAME_MAX) {
      add('name', `Must be 1 to ${LIVE_VIEW_NAME_MAX} characters.`);
    } else if (request.shared) {
      if (views.some((v) => v.shared && v.id !== exceptId && sameName(v.name, name)))
        add('name', 'A shared view of this name exists.');
    } else if (
      views.some(
        (v) =>
          !v.shared && v.ownerId === env.me().id && v.id !== exceptId && sameName(v.name, name),
      )
    ) {
      add('name', 'You already have a view of this name.');
    }

    const layout = request.layout as LiveViewLayout | undefined;
    let wanted: number | null = null;
    if (layout?.kind === 'fixed') {
      const presetOk = (LIVE_VIEW_PRESETS as readonly string[]).includes(layout.preset);
      if (!presetOk) add('layout.preset', 'Must be one of the presets.');
      const pagesOk =
        Number.isInteger(layout.pages) && layout.pages >= 1 && layout.pages <= LIVE_VIEW_MAX_PAGES;
      if (!pagesOk) add('layout.pages', `Must be a whole number from 1 to ${LIVE_VIEW_MAX_PAGES}.`);
      if (presetOk && pagesOk) wanted = layout.pages * slotsOfPreset(layout.preset);
    } else if (layout?.kind !== 'auto') {
      add('layout.preset', 'Must be one of the presets.');
    }

    const slots = Array.isArray(request.slots) ? request.slots : [];
    if (layout?.kind === 'auto') {
      if (slots.length > LIVE_VIEW_MAX_SLOTS)
        add('slots', `At most ${LIVE_VIEW_MAX_SLOTS} cameras.`);
      else if (slots.includes(null)) add('slots', 'An automatic view has no empty slots.');
    } else if (wanted !== null && slots.length !== wanted) {
      add('slots', `Must have ${wanted} slots for this preset and these pages.`);
    }
    const seen = new Set<string>();
    slots.forEach((slot, index) => {
      if (slot === null) return;
      if (typeof slot !== 'string' || !nameable(slot)) {
        add(`slots[${index}]`, 'No such camera.');
      } else if (seen.has(slot)) {
        add(`slots[${index}]`, 'This camera is already in the view.');
      } else {
        seen.add(slot);
      }
    });

    const seconds = (request.cycle as Partial<SaveLiveViewRequest['cycle']> | undefined)?.seconds;
    if (
      typeof seconds !== 'number' ||
      !Number.isInteger(seconds) ||
      seconds < LIVE_VIEW_CYCLE_MIN_S ||
      seconds > LIVE_VIEW_CYCLE_MAX_S
    ) {
      add(
        'cycle.seconds',
        `Must be a whole number from ${LIVE_VIEW_CYCLE_MIN_S} to ${LIVE_VIEW_CYCLE_MAX_S}.`,
      );
    }
    return errors;
  }

  const handlers: Phase1jHandlers = {
    'GET live-views': () => {
      const me = env.me().id;
      const own = views.filter((view) => !view.shared && view.ownerId === me).sort(byName);
      const shared = views.filter((view) => view.shared).sort(byName);
      return ok(200, { views: [...own, ...shared].map(asSeen), order: orderOfAll() });
    },

    'POST live-views': (request) => {
      if (request.shared && !env.me().isAdmin) return forbidden();
      const errors = validate(request, null);
      const limit = request.shared
        ? sharedCount() >= LIVE_VIEWS_SHARED_MAX && {
            path: 'name',
            message: `The server has ${LIVE_VIEWS_SHARED_MAX} shared views. Delete one first.`,
          }
        : privateCount() >= LIVE_VIEWS_PRIVATE_MAX && {
            path: 'name',
            message: `You have ${LIVE_VIEWS_PRIVATE_MAX} views. Delete one first.`,
          };
      if (limit) errors.push(limit);
      if (errors.length > 0) return invalid(errors);
      const created: StoredView = {
        id: nextId(),
        name: request.name.trim(),
        shared: request.shared,
        ownerId: env.me().id,
        layout: request.layout,
        slots: [...request.slots],
        cycle: { ...request.cycle },
        revision: 1,
        updatedAt,
      };
      views.push(created);
      return ok(201, asSeen(created));
    },

    'POST live-views/{viewId}/duplicate': (_request, viewId) => {
      const source = views.find((view) => view.id === viewId);
      if (!source || !readable(source)) return notFound();
      if (privateCount() >= LIVE_VIEWS_PRIVATE_MAX) {
        return invalid([
          { path: 'name', message: `You have ${LIVE_VIEWS_PRIVATE_MAX} views. Delete one first.` },
        ]);
      }
      // The copy holds only what its maker can see.
      const seen = asSeen(source);
      const copyName = `${source.name} (copy)`.slice(0, LIVE_VIEW_NAME_MAX);
      const taken = (name: string) =>
        views.some((v) => !v.shared && v.ownerId === env.me().id && sameName(v.name, name));
      let name = copyName;
      for (let number = 2; taken(name); number++) {
        const suffix = ` ${number}`;
        name = `${copyName.slice(0, LIVE_VIEW_NAME_MAX - suffix.length)}${suffix}`;
      }
      const copy: StoredView = {
        id: nextId(),
        name,
        shared: false,
        ownerId: env.me().id,
        layout: source.layout,
        slots: [...seen.slots],
        cycle: { ...source.cycle },
        revision: 1,
        updatedAt,
      };
      views.push(copy);
      return ok(201, asSeen(copy));
    },

    'PUT live-views/{viewId}': (request, viewId) => {
      const stored = views.find((view) => view.id === viewId);
      if (!stored || !readable(stored)) return notFound();
      const me = env.me();
      if ((stored.shared || request.shared !== stored.shared) && !me.isAdmin) return forbidden();
      if (request.revision !== stored.revision) {
        if (typeof request.revision !== 'number') {
          return invalid([{ path: 'revision', message: 'Required.' }]);
        }
        return changed();
      }
      const errors = validate(request, stored.id);
      if (errors.length > 0) return invalid(errors);
      stored.name = request.name.trim();
      // A shared view made private becomes the private view of the admin who did it.
      if (stored.shared && !request.shared) stored.ownerId = me.id;
      stored.shared = request.shared;
      stored.layout = request.layout;
      stored.slots = [...request.slots];
      stored.cycle = { ...request.cycle };
      stored.revision += 1;
      stored.updatedAt = updatedAt;
      return ok(200, asSeen(stored));
    },

    'DELETE live-views/{viewId}': (_request, viewId) => {
      const stored = views.find((view) => view.id === viewId);
      if (!stored || !readable(stored)) return notFound();
      if (stored.shared && !env.me().isAdmin) return forbidden();
      views.splice(views.indexOf(stored), 1);
      return noContent;
    },

    'PUT live-views/order': (request) => {
      const errors: FieldError[] = [];
      const given = Array.isArray(request.order) ? request.order : [];
      if (given.length > 1000) errors.push({ path: 'order', message: 'At most 1,000 cameras.' });
      const seen = new Set<string>();
      given.forEach((cameraId, index) => {
        if (seen.has(cameraId)) {
          errors.push({ path: `order[${index}]`, message: 'This camera is already in the list.' });
        }
        seen.add(cameraId);
      });
      if (errors.length > 0) return invalid(errors);
      // Ids that do not exist, or that the caller may not watch, are dropped, not refused.
      const kept = given.filter(nameable);
      orders.set(env.me().id, kept);
      return ok(200, { order: kept });
    },
  };

  return { handlers };
}
