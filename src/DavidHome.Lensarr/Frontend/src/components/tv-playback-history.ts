import './listing-pagination';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { titleCase } from '../utils/formatting';
import { playbackEvidenceLabel } from '../utils/playback-evidence-label';
import { LightDomElement } from './light-dom-element';
import { PagedListing } from '../controllers/paged-listing';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Media } from '../models/media';
import type { TvHistoryRecord, TvScopeContext } from '../services/tv-api';
import { tvHistory, tvHistorySeasons } from '../services/tv-api';
import { episodeLabel } from '../utils/episode-label';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

/** Compact playback history view for TV series scopes with viewer filter and season dropdown. */
export class TvPlaybackHistory extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    root: { attribute: false },
    scope: { attribute: false },
    revision: { type: Number },
  };
  workspace!: WorkspaceHost;
  root!: Pick<Media, 'key' | 'title' | 'kind'>;
  scope?: { key: string; title: string; kind: string };
  revision = 0;
  private records?: PagedListing<TvHistoryRecord>;
  private seasons?: PagedListing<TvScopeContext>;
  private viewer = '';
  private viewerName = '';
  private viewerId = '';
  private seasonScopeKey = '';
  private signature = '';
  private renderRevision = 0;
  private pendingEpoch = 0;

  protected override updated(_changed: PropertyValues) {
    if (!this.root) return;
    const host = {
      addController() {},
      requestUpdate: () => this.requestUpdate(),
    } as unknown as WorkspaceHost;
    const signature =
      this.root.key + ':' + (this.scope?.key || this.root.key) + ':' + this.revision;
    if (signature === this.signature && this.records) return;
    this.signature = signature;
    this.records?.cancel();
    this.seasons?.cancel();
    this.viewer = '';
    this.viewerName = '';
    this.viewerId = '';
    this.seasonScopeKey = '';
    this.records = new PagedListing<TvHistoryRecord>(
      host,
      (query, signal) => {
        const params = new URLSearchParams(query);
        if (this.viewerId) params.set('personId', this.viewerId);
        else if (this.viewer) params.set('viewer', this.viewer);
        if (this.seasonScopeKey) params.set('seasonScopeKey', this.seasonScopeKey);
        return tvHistory(this.root.key, this.scope?.key || this.root.key, params, signal);
      },
      () => this.requestUpdate(),
    );
    this.records.state.pageSize = 4;
    void this.loadRecords();
    this.seasons = undefined;
    if (this.root.kind === 'series' && !this.scope) {
      this.seasons = new PagedListing<TvScopeContext>(
        host,
        (query, signal) => tvHistorySeasons(this.root.key, query, signal),
        () => this.requestUpdate(),
      );
      this.seasons.state.pageSize = 96;
      void this.seasons.load();
    }
  }

  override connectedCallback() {
    super.connectedCallback();
    this.signature = '';
    this.requestUpdate();
  }

  override disconnectedCallback() {
    this.records?.cancel();
    this.seasons?.cancel();
    super.disconnectedCallback();
  }

  private async loadRecords() {
    if (!this.records) return;
    const epoch = ++this.pendingEpoch;
    const pending = this.records.load(new URLSearchParams());
    this.requestUpdate();
    await pending;
    if (epoch === this.pendingEpoch) this.requestUpdate();
  }

  selectViewer(id: string, name: string) {
    this.viewer = '';
    this.viewerId = id;
    this.viewerName = name;
    this.records?.reset();
    void this.loadRecords();
    this.requestUpdate();
  }

  setViewerFromInput(value: string) {
    this.viewer = value;
    this.viewerId = '';
    this.viewerName = '';
    this.records?.reset();
    void this.loadRecords();
    this.requestUpdate();
  }

  selectSeason(key: string) {
    this.seasonScopeKey = key;
    this.records?.reset();
    void this.loadRecords();
    this.requestUpdate();
  }

  render() {
    const revision = ++this.renderRevision;
    const isMasterSeries = this.root.kind === 'series';
    const showSeasons = isMasterSeries && !this.scope;

    return html`<section class="tv-history" aria-label="Playback records">
      <h3>Playback records for ${this.scope?.title ?? this.root.title}</h3>
      <p class="cleanup-guidance">
        ${this.scope ? 'Playback records for this exact catalog scope, across all viewers.' : 'Playback records for this title, including retained historical evidence.'}
        Unmapped episode evidence remains in series history. A qualified play is a duration
        threshold; reported progress is shown separately.
      </p>
      <div class="tv-history-controls">
        <div class="filter-row">
          <label class="filter-field"
            >Viewer<input
              type="search"
              aria-label="Filter by viewer name"
              @input=${(e: Event) => this.setViewerFromInput((e.target as HTMLInputElement).value)}
              .value=${this.viewerName || this.viewer}
          /></label>
          ${
            showSeasons
              ? html`<label class="filter-field"
                  >Season<select
                    aria-label="Filter by season"
                    .value=${live(this.seasonScopeKey)}
                    @change=${(e: Event) => this.selectSeason((e.target as HTMLSelectElement).value)}
                  >
                    <option value="">All seasons</option>
                    ${
                      this.seasonScopeKey &&
                      !this.seasons?.state.items.some((s) => s.key === this.seasonScopeKey)
                        ? html`<option value=${this.seasonScopeKey} selected>Specials</option>`
                        : nothing
                    }
                    ${this.seasons?.state.items.map(
                      (season) =>
                        html`<option
                          value=${season.key}
                          ?selected=${season.key === this.seasonScopeKey}
                        >
                          ${season.seasonNumber == null ? 'Unknown season' : season.seasonNumber === 0 ? 'Specials' : `Season ${season.seasonNumber}`}
                        </option>`,
                    )}
                  </select></label
                >`
              : nothing
          }
        </div>
      </div>
      ${
        this.seasons &&
        (this.seasons.state.hasMore || this.seasons.state.page > 1 || this.seasons.state.error)
          ? html`<listing-pagination
              label="Season choices"
              singularLabel="Season"
              .listing=${this.seasons}
              .revision=${revision}
              .fixedSize=${true}
            ></listing-pagination>`
          : nothing
      }
      ${this.records?.state.loading ? html`<p role="status">Loading playback records…</p>` : nothing}
      <div class="tv-playback-list">
        ${
          !this.records?.state.loading &&
          !this.records?.state.error &&
          this.records?.state.items.length === 0
            ? html`<p>No playback records found.</p>`
            : this.records?.state.items.map(
                (record) =>
                  html`<article class="tv-playback-row">
                    <div class="record-header">
                      <strong>${record.title}</strong
                      ><span
                        >${record.seriesTitle || this.root.title} ·
                        ${this.root.kind === 'series' ? episodeLabel(record.seasonNumber, record.episodeNumber) : nothing}</span
                      >
                    </div>
                    <span class="tv-person">${record.personName}</span>
                    <time datetime=${record.startedAt}
                      >${new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'long' }).format(new Date(record.startedAt))}</time
                    >
                    <span
                      >${watchHours(record.watchTime.hours, record.watchTime)} hours ·
                      ${record.qualified ? 'Qualified play' : 'Playback record'}</span
                    >${watchTimeDetails(record.watchTime, true)}
                    <span
                      >${record.progressPercent == null ? 'Progress not reported' : `Reported progress: ${record.progressPercent}%`}
                      ·
                      ${record.connectionName || titleCase(record.mediaServer)}${record.provider !== record.mediaServer ? ` via ${titleCase(record.provider)}` : ''}
                      · ${playbackEvidenceLabel(record.evidence)}</span
                    >
                    ${!record.sourceItemId ? html`<span class="field-help">Current mapping unavailable; historical metadata retained</span>` : nothing}
                  </article>`,
              )
        }
      </div>
      ${this.records ? html`<listing-pagination label="Playback records" singularLabel="Playback record" .listing=${this.records} .revision=${revision} .fixedSize=${true}></listing-pagination>` : nothing}
    </section>`;
  }
}
customElements.define('tv-playback-history', TvPlaybackHistory);
