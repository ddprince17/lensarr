import { html, nothing } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { number } from '../utils/formatting';

export function watchHours(hours: number | null, time?: WatchTime, suffix = '') {
  return html`<span title=${time?.source ?? 'Duration unavailable'}
    >${time?.estimatedPlays ? '≈ ' : ''}${number(hours)}${suffix}</span
  >`;
}

export function watchTimeDetails(time?: WatchTime, collapsible = false) {
  if (!time?.estimatedPlays) return nothing;
  const explanation = html`<div class="watch-time-estimate field-help mt-1">
    ${time.knownHours != null ? `${number(time.knownHours)} known hrs + ` : ''}${number(time.estimatedHours)}
    estimated hrs · ${number(time.estimatedPlays)} ${time.estimatedPlays === 1 ? 'play' : 'plays'} ·
    ${time.activityEstimatedPlays === time.estimatedPlays ? 'Matched playback activity' : 'Full viewing assumed for runtime estimates'}${time.missingDurationPlays ? ` · ${number(time.missingDurationPlays)} ${time.missingDurationPlays === 1 ? 'play' : 'plays'} with unknown duration` : ''}
    ${
      time.activityEstimatedPlays
        ? html`<span class="block"
            >Includes ${number(time.activityEstimatedHours ?? null)} estimated hrs from
            ${number(time.activityEstimatedPlays)} matched Jellyfin playback
            ${time.activityEstimatedPlays === 1 ? 'interval' : 'intervals'}. Elapsed time includes
            pauses and is capped at runtime when known. Incomplete or ambiguous pairs stay
            unknown.</span
          >`
        : nothing
    }
  </div>`;
  return collapsible
    ? html`<details class="watch-time-disclosure">
        <summary>Time breakdown</summary>
        ${explanation}
      </details>`
    : explanation;
}
