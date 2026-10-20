import { html, nothing } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { number } from '../utils/formatting';

export function watchHours(hours: number | null, time?: WatchTime, suffix = '') {
  return html`<span title=${time?.source ?? 'Duration unavailable'}
    >${time?.estimatedPlays ? '≈ ' : ''}${number(hours)}${suffix}</span
  >`;
}

export function watchTimeDetails(time?: WatchTime) {
  if (!time?.estimatedPlays) return nothing;
  return html`<div class="watch-time-estimate field-help mt-1">
    ${time.knownHours != null ? `${number(time.knownHours)} known hrs + ` : ''}${number(time.estimatedHours)}
    estimated hrs · ${number(time.estimatedPlays)} ${time.estimatedPlays === 1 ? 'play' : 'plays'} ·
    Full viewing
    assumed${time.missingDurationPlays ? ` · ${number(time.missingDurationPlays)} ${time.missingDurationPlays === 1 ? 'play' : 'plays'} with unknown duration` : ''}
    ${
      time.counterEstimatedPlays
        ? html`<span class="block"
            >Includes ${number(time.counterEstimatedHours ?? null)} estimated hrs from
            ${number(time.counterEstimatedPlays)} all-time Jellyfin counter
            ${time.counterEstimatedPlays === 1 ? 'play' : 'plays'}; individual dates
            unavailable.</span
          >`
        : nothing
    }
  </div>`;
}
