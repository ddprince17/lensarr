import { html, nothing } from 'lit';
import type { WatchTime } from '../models/watch-time';
import { date, number } from '../utils/formatting';

export function plexWatchTime(time: WatchTime | undefined) {
  if (time?.plexAllTimeHours == null) return nothing;
  return html`<div class="plex-watch-time field-help mb-4">
    <strong>Plex watch time · All time</strong>
    <div>
      ${number(time.plexAllTimeHours)} hrs · ${number(time.plexAllTimeMovieHours)} movie hrs ·
      ${number(time.plexAllTimeSeriesHours)} TV hrs
    </div>
    <div>All server libraries · Updated ${date(time.plexUpdatedAt)}</div>
  </div>`;
}
