/** The Alerts page's addresses: `#/alerts` the feed, `#/alerts/rules` the rules, `…/rules/<id|new>` the editor. */
export const ALERTS_HREF = '#/alerts';
export const RULES_HREF = '#/alerts/rules';
export const ruleHref = (id: string) => `${RULES_HREF}/${encodeURIComponent(id)}`;

export type AlertsTab = 'feed' | 'rules';

/** What the address asks for: the tab, and in Rules the rule being edited (`new` for a new one). */
export function alertsPlace(path: string): { tab: AlertsTab; editing: string | null } {
  const [first = '', second] = (path.split('?')[0] ?? '').split('/');
  if (first !== 'rules') return { tab: 'feed', editing: null };
  return { tab: 'rules', editing: second ? decodeURIComponent(second) : null };
}
