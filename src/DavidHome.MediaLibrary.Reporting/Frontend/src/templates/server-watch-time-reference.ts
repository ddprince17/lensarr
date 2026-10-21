import { html } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { dateTime, number } from '../utils/formatting';

export function serverWatchTimeReference(time: WatchTime) {
  const content =
    time.plexAllTimeHours != null
      ? html`<p>
            <strong>${number(time.plexAllTimeHours)} hrs</strong> reported across all time and all
            server libraries.
          </p>
          <p class="field-help">
            ${number(time.plexAllTimeMovieHours)} movie hrs · ${number(time.plexAllTimeSeriesHours)}
            TV hrs · Updated ${dateTime(time.plexUpdatedAt)}
          </p>
          <p class="field-help">
            This reference can include removed titles and a wider scope than the selected period. It
            is never added on top of overlapping session or estimated hours.
          </p>`
      : html`<p class="field-help">
          Unavailable in this connection's imported data. The combined summary uses its available
          playback evidence.
        </p>`;
  return html`<details class="person-reference">
    <summary>Server-reported reference</summary>
    ${content}
  </details>`;
}
