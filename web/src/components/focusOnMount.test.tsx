import { useRef, type ReactElement } from 'react';
import { createPortal } from 'react-dom';
import { createRoot } from 'react-dom/client';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AdoptModal } from '../screens/AdoptModal';
import { SidePanel } from './SidePanel';
import { useFocusTrap } from './useFocusTrap';

/*
 * A dialog, a panel or a form takes the focus in the commit that shows it (a layout effect), not
 * after the first paint: a key pressed at once, or a password manager filling in, must not go to
 * the page behind. Testing Library's `render` runs the passive effects before it returns, so it
 * cannot tell the two apart; these tests render without it and look at the focus at the moment the
 * element first appears in the page (a mutation observer is told in the same task as the commit,
 * before the passive effects, which React runs in a task of their own).
 */

const environment = globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean };
let saved: boolean | undefined;

beforeEach(() => {
  saved = environment.IS_REACT_ACT_ENVIRONMENT;
  environment.IS_REACT_ACT_ENVIRONMENT = false;
});

afterEach(() => {
  environment.IS_REACT_ACT_ENVIRONMENT = saved;
  document.body.innerHTML = '';
});

/** Renders `ui`, and says whether `find`'s element had the focus the first time it was in the page. */
async function focusedWhenFirstSeen(
  ui: ReactElement,
  find: () => Element | null,
): Promise<boolean> {
  const host = document.body.appendChild(document.createElement('div'));
  const root = createRoot(host);
  const answer = await new Promise<boolean>((resolve) => {
    const observer = new MutationObserver(() => {
      const found = find();
      if (!found) return;
      observer.disconnect();
      resolve(document.activeElement === found);
    });
    observer.observe(document.body, { childList: true, subtree: true });
    root.render(ui);
  });
  root.unmount();
  return answer;
}

function Trapped() {
  const layer = useRef<HTMLDivElement>(null);
  const box = useRef<HTMLDivElement>(null);
  useFocusTrap(layer, box, { onEscape: () => undefined });
  return createPortal(
    <div ref={layer}>
      <div ref={box}>
        <button type="button">First</button>
        <button type="button">Second</button>
      </div>
    </div>,
    document.body,
  );
}

const byText = (selector: string, text: string) => () =>
  Array.from(document.querySelectorAll(selector)).find((element) => element.textContent === text) ??
  null;

test('the side panel takes the focus as it appears', async () => {
  const ui = (
    <SidePanel title="Gate" onClose={() => undefined}>
      <p>Details</p>
    </SidePanel>
  );

  expect(await focusedWhenFirstSeen(ui, byText('h2', 'Gate'))).toBe(true);
});

test('the modal side panel takes the focus as it appears', async () => {
  const ui = (
    <SidePanel title="New camera" mode="modal" onClose={() => undefined}>
      <button type="button">Save</button>
    </SidePanel>
  );

  expect(await focusedWhenFirstSeen(ui, byText('h2', 'New camera'))).toBe(true);
});

test('the focus trap takes the focus as it appears', async () => {
  expect(await focusedWhenFirstSeen(<Trapped />, byText('button', 'First'))).toBe(true);
});

test('the adopt dialog hands the focus to the first camera found once the search ends', async () => {
  const box = createMockControlPlane();
  const host = document.body.appendChild(document.createElement('div'));
  const root = createRoot(host);
  root.render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AdoptModal onClose={() => undefined} onAdopted={() => undefined} />
    </ApiContext>,
  );

  await vi.waitFor(() => {
    const first = document.querySelector('[role="dialog"] ul button');
    expect(first).not.toBeNull();
    expect(document.activeElement).toBe(first);
  });
  root.unmount();
});

test('the adopt dialog takes the focus as it appears', async () => {
  const box = createMockControlPlane();
  const ui = (
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AdoptModal onClose={() => undefined} onAdopted={() => undefined} />
    </ApiContext>
  );

  // While the cameras are being looked for the dialog itself holds the focus.
  expect(await focusedWhenFirstSeen(ui, () => document.querySelector('[role="dialog"]'))).toBe(
    true,
  );
});
