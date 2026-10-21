import { html, nothing } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { number } from '../utils/formatting';

export function watchTimeSummary(time: WatchTime) {
  return html`<span class="watch-time-summary">
    ${time.knownHours != null ? html`<span><strong>${number(time.knownHours)}</strong> known hours</span>` : nothing}
    ${time.estimatedPlays ? html`<span><strong>≈ ${number(time.estimatedHours)}</strong> estimated hours</span>` : nothing}
    ${time.missingDurationPlays ? html`<span>${number(time.missingDurationPlays)} ${time.missingDurationPlays === 1 ? 'record' : 'records'} with unavailable duration</span>` : nothing}
    ${time.hours == null && !time.missingDurationPlays ? html`<span>Watch time unavailable for this period</span>` : nothing}
  </span>`;
}
