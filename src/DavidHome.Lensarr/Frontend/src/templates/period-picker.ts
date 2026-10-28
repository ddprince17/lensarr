import { html } from 'lit';
import type { WorkspaceHost } from '../models/workspace-host';

export function periodPicker(workspace: WorkspaceHost) {
  return html`<select
    aria-label="Reporting period"
    .value=${workspace.days}
    @change=${(event: Event) => workspace.changePeriod((event.target as HTMLSelectElement).value)}
  >
    <option value="30">Last 30 days</option>
    <option value="90">Last 90 days</option>
    <option value="365">Last year</option>
    <option value="">All recorded history</option>
  </select>`;
}
