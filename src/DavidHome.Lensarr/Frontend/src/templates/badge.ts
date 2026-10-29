import { html } from 'lit';
import { titleCase } from '../utils/formatting';
export function badge(status: string) {
  return html`<span
    class="tag ${['ready', 'completed', 'succeeded', 'accepted', 'deleted', 'active', 'eligible'].includes(status) ? 'green' : ['uncertain', 'failed', 'expired'].includes(status) ? 'red' : 'amber'}"
    >${titleCase(status)}</span
  >`;
}
