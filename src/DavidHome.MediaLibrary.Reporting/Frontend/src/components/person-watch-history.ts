import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import type { PeopleController } from '../controllers/people-controller';
import { watchHours } from '../templates/watch-hours';
import { dateTime, number, titleCase } from '../utils/formatting';

export class PersonWatchHistory extends ControllerView<PeopleController> {
  private changePage(delta: number): void {
    const history = this.controller.state.activityReport?.activity;
    if (!history) return;
    this.controller.state.activityPage = history.page + delta;
    void this.controller.loadActivity();
  }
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
        <div class="muted text-xs">${evidence}</div>
      </td>
      <td>${dateTime(item.startedAt)}</td>
      <td>
        ${titleCase(item.mediaServer)}${item.provider !== item.mediaServer ? html`<div class="muted text-xs">via ${titleCase(item.provider)}</div>` : nothing}
      </td>
      <td>${watchHours(item.watchTime.hours, item.watchTime, ' hrs')}</td>
    </tr>`;
  }
  private rows() {
    const s = this.controller.state;
    if (s.activityLoading) return html`<p class="field-help" role="status">Loading watches…</p>`;
    const items = s.activityReport?.activity.items;
    if (!items?.length)
      return html`<p class="field-help">
        No retained playback records in this period. Source details may still contain
        server-reported totals.
      </p>`;
    return html`<div class="table-wrap">
      <table>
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
    return html`<section aria-label="Recent watches" aria-busy=${s.activityLoading}>
      <p class="field-help">
        Selected playback records are shown below. Server-wide totals and provider counters cannot
        identify individual watches.
      </p>
      ${this.rows()}
      <nav class="people-pagination" aria-label="Activity pages">
        <span class="muted text-xs"
          >${number(history.total)} playback records · Page ${history.page} of
          ${Math.max(1, Math.ceil(history.total / history.pageSize))}</span
        >
        <div class="flex gap-2">
          <button
            class="button small"
            ?disabled=${s.activityLoading || history.page <= 1}
            @click=${() => this.changePage(-1)}
          >
            Previous watches
          </button>
          <button
            class="button small"
            ?disabled=${s.activityLoading || history.page * history.pageSize >= history.total}
            @click=${() => this.changePage(1)}
          >
            Next watches
          </button>
        </div>
      </nav>
    </section>`;
  }
}
customElements.define('person-watch-history', PersonWatchHistory);
