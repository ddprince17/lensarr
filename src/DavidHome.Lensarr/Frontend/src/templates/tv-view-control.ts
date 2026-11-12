import { html } from 'lit';
import { live } from 'lit/directives/live.js';
import type { TvViewMode } from '../models/tv-view-mode';

/** One display choice shared by Library, Cleanup and scoped TV details. */
export function tvViewControl(
  mode: TvViewMode,
  change: (mode: TvViewMode) => void,
  accessibleName: string,
) {
  return html`<label class="tv-filter-control tv-view-control"
    ><span>View</span
    ><select
      aria-label=${accessibleName}
      .value=${live(mode)}
      @change=${(event: Event) => change((event.target as HTMLSelectElement).value as TvViewMode)}
    >
      <option value="grouped">Grouped</option>
      <option value="seasons">Seasons</option>
      <option value="episodes">Episodes</option>
    </select></label
  >`;
}
