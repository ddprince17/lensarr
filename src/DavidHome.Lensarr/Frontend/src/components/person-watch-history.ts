import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import type { PeopleController } from '../controllers/people-controller';
import { watchHours } from '../templates/watch-hours';
import './listing-pagination';
import { dateTime, number, titleCase } from '../utils/formatting';
import { episodeLabel } from '../utils/episode-label';

export class PersonWatchHistory extends ControllerView<PeopleController> {
  private entry(item: PersonWatchActivity) {
    const evidence =
      item.evidence === 'nativeHistory' || item.watchTime.knownHours == null
        ? 'Playback record'
        : item.qualified
          ? 'Qualified measured play'
          : 'Short measured session';
    return html`<tr>
      <td>
        <strong>${item.title}</strong
        >${item.seriesTitle ? html`<div class="muted text-xs">${item.seriesTitle}</div>` : nothing}
        ${
          item.kind === 'episode'
            ? html`<div class="muted text-xs">
                ${episodeLabel(item.seasonNumber, item.episodeNumber)}
              </div>`
            : nothing
        }
        <div class="muted text-xs">${evidence}</div>
        <div class="muted text-xs">
          ${item.progressPercent == null ? 'Progress not reported' : `Reported progress: ${number(item.progressPercent)}%`}
        </div>
      </td>
      <td data-label="When"><div>${dateTime(item.startedAt)}</div></td>
      <td data-label="Platform">
        <div>
          ${titleCase(item.mediaServer)}${item.provider !== item.mediaServer ? html`<div class="muted text-xs">via ${titleCase(item.provider)}</div>` : nothing}
        </div>
      </td>
      <td data-label="Watch time">
        <div>${watchHours(item.watchTime.hours, item.watchTime, ' hrs')}</div>
      </td>
    </tr>`;
  }
  private rows() {
    if (this.controller.activityListing.state.loading)
      return html`<p class="field-help" role="status">Loading watches…</p>`;
    const items = this.controller.activityListing.state.items;
    if (!items?.length)
      return html`<p class="field-help">
        No retained playback records in this period. Sources & calculations may still show a
        separate server dashboard total.
      </p>`;
    return html`<div class="table-wrap">
      <table class="watch-history-table" aria-label="Watch history">
        <thead>
          <tr>
            <th>Title</th>
            <th>When</th>
            <th>Platform</th>
            <th>Watch time</th>
          </tr>
        </thead>
        <tbody>
          ${items.map((item) => this.entry(item))}
        </tbody>
      </table>
    </div>`;
  }
  render() {
    const s = this.controller.state;
    const history = s.activityReport?.activity;
    if (!history) return nothing;
    return html`<section
      aria-label="Watch history"
      aria-busy=${this.controller.activityListing.state.loading}
    >
      <p class="field-help">
        Recorded watches are shown newest first. Use Next to browse older watches. Server-wide
        totals and provider counters cannot identify individual watches.
      </p>
      ${this.rows()}
      <listing-pagination
        label="Watches"
        .listing=${this.controller.activityListing}
        .revision=${this.revision}
      ></listing-pagination>
    </section>`;
  }
}
customElements.define('person-watch-history', PersonWatchHistory);
