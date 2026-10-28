import { html, nothing } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { dateTime, number } from '../utils/formatting';

export function serverWatchTimeReference(time: WatchTime) {
  if (time.plexAllTimeHours == null) return nothing;
  return html`<details class="server-dashboard-total">
    <summary>
      Server dashboard total <span class="field-help">All time · all libraries</span>
    </summary>
    <div>
      <p>
        <strong>${number(time.plexAllTimeHours)} hrs</strong> reported across all time and all
        server libraries.
      </p>
      <p class="field-help">
        ${number(time.plexAllTimeMovieHours)} movie hrs · ${number(time.plexAllTimeSeriesHours)} TV
        hrs · Updated ${dateTime(time.plexUpdatedAt)}
      </p>
      <p class="field-help">
        This reference can include removed titles and a wider scope than the selected period. It is
        never added on top of overlapping session or estimated hours.
      </p>
    </div>
  </details>`;
}
