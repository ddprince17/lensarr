import './listing-pagination';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { titleCase } from '../utils/formatting';
import { playbackEvidenceLabel } from '../utils/playback-evidence-label';
import { LightDomElement } from './light-dom-element';
import { PagedListing } from '../controllers/paged-listing';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Media } from '../models/media';
import type { TvNode } from '../models/tv-node';
import type { Person } from '../models/person';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import { tvPeople, tvActivity } from '../services/tv-api';
import { episodeLabel } from '../utils/episode-label';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

/** Complete person playback pages scoped on the server, with individual repeat records retained. */
export class TvPlaybackHistory extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    root: { attribute: false },
    scope: { attribute: false },
    sourceLabels: { attribute: false },
    revision: { type: Number },
  };
  workspace!: WorkspaceHost;
  root!: Media;
  scope?: TvNode;
  sourceLabels: Record<string, string> = {};
  revision = 0;
  private people?: PagedListing<Person>;
  private records?: PagedListing<PersonWatchActivity>;
  private person = '';
  private personName = '';
  private days = '';
  private source = '';
  private signature = '';

  protected override updated(_changed: PropertyValues) {
    if (!this.root) return;
    if (!this.people) {
      this.people = new PagedListing<Person>(
        this.workspace,
        (query, signal) => tvPeople(this.workspace.admin, query, signal),
        (page) => {
          if (!this.person && page.items.length) {
            this.person = page.items[0].id;
            void this.loadRecords();
          }
          this.requestUpdate();
        },
      );
      void this.people.load();
      this.records = new PagedListing<PersonWatchActivity>(
        this.workspace,
        async (query, signal) => {
          if (!this.person) return { items: [], hasMore: false, nextCursor: null, pageSize: 24 };
          const group = this.scope?.complete && this.scope.seasonNumber != null;
          const route = group
            ? `/tv/${encodeURIComponent(this.root.key)}/seasons/${this.scope!.seasonNumber}/history/${encodeURIComponent(this.person)}`
            : `/people/${encodeURIComponent(this.person)}/activity`;
          const params = new URLSearchParams(query);
          params.set('titleKey', this.root.key);
          if (group && this.scope!.episodeNumber != null)
            params.set('episode', String(this.scope!.episodeNumber));
          if (this.days) params.set('days', this.days);
          if (this.source) params.set('sourceItemId', this.source);
          return tvActivity(route, params, signal);
        },
        () => this.requestUpdate(),
      );
    }
    const signature = this.root.key + ':' + this.scope?.key;
    if (signature !== this.signature) {
      this.signature = signature;
      this.source = this.scope && !this.scope.complete ? this.scope.sourceItemIds[0] || '' : '';
      this.records?.reset();
      if (this.person) void this.loadRecords();
    }
  }
  override disconnectedCallback() {
    this.people?.cancel();
    this.records?.cancel();
    super.disconnectedCallback();
  }
  private async loadRecords(search = this.records?.searchTerm || '') {
    if (!this.records) return;
    const pending = this.records.load(new URLSearchParams({ search }));
    this.requestUpdate();
    await pending;
    this.requestUpdate();
  }
  selectPerson(id: string, name: string) {
    this.person = id;
    this.personName = name;
    this.records?.reset();
    void this.loadRecords();
    this.requestUpdate();
  }

  render() {
    return html`<section class="tv-history" aria-label="Episode playback records">
      <h3>Playback records for ${this.scope?.item.title ?? this.root.title}</h3>
      <p class="cleanup-guidance">
        ${this.source ? `Exact episode copy on ${this.scope?.sourceLabels[this.scope.item.sources.find((source) => source.id === this.source)?.connectionId || ''] || 'the selected server'}.` : this.scope ? 'All verified catalog copies in this selected scope.' : 'Playback records for this series, including retained historical evidence.'}
        Unmapped episode evidence remains in series history. A qualified play is a duration
        threshold; reported progress is shown separately.
      </p>
      <div class="tv-history-controls">
        <label
          >Person<select
            aria-label="Person for episode history"
            .value=${live(this.person)}
            @change=${(e: Event) => {
              this.person = (e.target as HTMLSelectElement).value;
              this.records?.reset();
              void this.loadRecords();
            }}
          >
            <option value="">Choose a person</option>
            ${this.person && !this.people?.state.items.some((person) => person.id === this.person) ? html`<option value=${this.person}>${this.personName || 'Selected person'}</option>` : nothing}
            ${this.people?.state.items.map((person) => html`<option value=${person.id}>${person.name}</option>`)}
          </select></label
        >
        <label
          >Activity period<select
            aria-label="Episode history period"
            .value=${live(this.days)}
            @change=${(e: Event) => {
              this.days = (e.target as HTMLSelectElement).value;
              this.records?.reset();
              void this.loadRecords();
            }}
          >
            <option value="">All recorded history</option>
            <option value="30">Last 30 days</option>
            <option value="365">Last 365 days</option>
          </select></label
        >
        ${
          this.scope?.sourceItemIds.length && this.scope.item.sources.length
            ? html`<label
                >Episode copy<select
                  aria-label="Episode history copy"
                  .value=${live(this.source)}
                  @change=${(e: Event) => {
                    this.source = (e.target as HTMLSelectElement).value;
                    this.records?.reset();
                    void this.loadRecords();
                  }}
                >
                  ${this.scope.complete ? html`<option value="">All verified copies in scope</option>` : nothing}
                  ${this.scope.item.sources.filter((source) => this.scope!.sourceItemIds.includes(source.id)).map((source) => html`<option value=${source.id}>${this.scope!.sourceLabels[source.connectionId] || source.connectionId} · ${source.libraryName}</option>`)}
                </select></label
              >`
            : nothing
        }
      </div>
      ${
        this.people
          ? html`<label
                >Find a person<input
                  type="search"
                  aria-label="Find person for episode history"
                  @input=${(e: Event) => {
                    void this.people!.load(
                      new URLSearchParams({ search: (e.target as HTMLInputElement).value }),
                    );
                  }} /></label
              ><listing-pagination
                label="People"
                singularLabel="Person"
                .listing=${this.people}
                .revision=${this.revision}
              ></listing-pagination>`
          : nothing
      }
      <button
        class="button small"
        @click=${() => {
          this.scope = undefined;
          this.source = '';
          this.signature = this.root.key + ':undefined';
          this.records?.reset();
          void this.loadRecords();
        }}
      >
        View playback records for this series
      </button>
      <p class="cleanup-guidance">
        ${this.days ? `Last ${this.days} days` : 'All recorded history'} · each row is an imported
        playback record; repeated plays remain separate.
      </p>
      <label
        >Search playback records<input
          type="search"
          aria-label="Search episode playback records"
          @input=${(e: Event) => void this.loadRecords((e.target as HTMLInputElement).value)}
      /></label>
      ${this.records?.state.loading ? html`<p role="status">Loading playback records…</p>` : nothing}
      <div class="tv-playback-list">
        ${this.records?.state.items.map(
          (record) =>
            html`<article class="tv-playback-row">
              <strong>${record.title}</strong
              ><span
                >${record.seriesTitle || this.root.title} ·
                ${episodeLabel(record.seasonNumber, record.episodeNumber)}</span
              >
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
                ${this.sourceLabels[record.mediaServerConnectionId] || `${titleCase(record.mediaServer)} (${record.mediaServerConnectionId})`}${record.provider !== record.mediaServer ? ` via ${titleCase(record.provider)}` : ''}
                · ${playbackEvidenceLabel(record.evidence)}</span
              >
              <span class="field-help"
                >${record.sourceItemId ? 'Exact catalog episode mapping' : 'Current episode mapping unavailable; historical metadata retained'}</span
              >
            </article>`,
        )}
      </div>
      ${this.person && !this.records?.state.loading && !this.records?.state.items.length ? html`<p>No imported playback records for ${this.scope ? 'this selected episode/season scope' : 'this series'} in this period. This does not prove there was no viewing on other servers or outside imported evidence.</p>` : nothing}
      ${this.records ? html`<listing-pagination label="Playback records" singularLabel="Playback record" .listing=${this.records} .revision=${this.revision}></listing-pagination>` : nothing}
    </section>`;
  }
}
customElements.define('tv-playback-history', TvPlaybackHistory);
