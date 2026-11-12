import './listing-pagination';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { titleCase } from '../utils/formatting';
import { playbackEvidenceLabel } from '../utils/playback-evidence-label';
import { LightDomElement } from './light-dom-element';
import { PagedListing } from '../controllers/paged-listing';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Media } from '../models/media';
import type { MediaPathContext } from '../models/media-path-context';
import type { TvPlaybackSource } from '../models/tv-playback-source';
import type { Person } from '../models/person';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import { tvPeople, tvActivity, tvSources } from '../services/tv-api';
import { episodeLabel } from '../utils/episode-label';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

/** Complete person playback pages scoped on the server, with individual repeat records retained. */
export class TvPlaybackHistory extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    root: { attribute: false },
    scope: { attribute: false },
    revision: { type: Number },
  };
  workspace!: WorkspaceHost;
  root!: Pick<Media, 'key' | 'title' | 'kind'>;
  scope?: MediaPathContext;
  private sourceLabels: Record<string, string> = {};
  private copies?: PagedListing<TvPlaybackSource>;
  revision = 0;
  private people?: PagedListing<Person>;
  private records?: PagedListing<PersonWatchActivity>;
  private person = '';
  private personName = '';
  private days = '';
  private source = '';
  private sourceName = '';
  private sourceConnection = '';
  private signature = '';
  private renderRevision = 0;

  protected override updated(_changed: PropertyValues) {
    if (!this.root) return;
    const host = {
      addController() {},
      requestUpdate: () => this.requestUpdate(),
    } as unknown as WorkspaceHost;
    if (!this.people) {
      this.people = new PagedListing<Person>(
        host,
        (query, signal) => tvPeople(this.workspace.admin, query, signal),
        (page) => {
          if (!this.person && page.items.length) {
            this.person = page.items[0].id;
            this.personName = page.items[0].name;
            void this.loadRecords();
          }
          this.requestUpdate();
        },
      );
      void this.people.load();
      this.records = new PagedListing<PersonWatchActivity>(
        host,
        async (query, signal) => {
          if (!this.person) return { items: [], hasMore: false, nextCursor: null, pageSize: 24 };
          const route = this.scope
            ? `/tv/${encodeURIComponent(this.root.key)}/scopes/${encodeURIComponent(this.scope.key)}/history/${encodeURIComponent(this.person)}`
            : `/people/${encodeURIComponent(this.person)}/activity`;
          const params = new URLSearchParams(query);
          params.set('titleKey', this.root.key);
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
      this.source = '';
      this.sourceName = '';
      this.sourceConnection = '';
      this.sourceLabels = {};
      this.copies?.cancel();
      this.copies = undefined;
      if (this.scope) {
        const root = this.root.key,
          scope = this.scope.key;
        this.copies = new PagedListing(
          host,
          (query, signal) => tvSources(root, scope, query, signal),
          (page) => {
            for (const copy of page.items)
              this.sourceLabels[copy.connectionId] = copy.connectionName;
            this.sourceLabels = Object.fromEntries(Object.entries(this.sourceLabels).slice(-64));
            this.requestUpdate();
          },
        );
        this.copies.state.pageSize = 12;
        void this.copies.load();
      }
      this.records?.reset();
      if (this.person) void this.loadRecords();
    }
  }
  override disconnectedCallback() {
    this.people?.cancel();
    this.records?.cancel();
    this.copies?.cancel();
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
    const revision = ++this.renderRevision;
    return html`<section class="tv-history" aria-label="Episode playback records">
      <h3>Playback records for ${this.scope?.title ?? this.root.title}</h3>
      <p class="cleanup-guidance">
        ${this.source ? `Exact episode copy on ${this.sourceConnection || 'the selected server'}.` : this.scope ? 'Playback records for this exact catalog scope, across its server copies.' : 'Playback records for this title, including retained historical evidence.'}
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
              this.personName =
                this.people?.state.items.find((person) => person.id === this.person)?.name ??
                (this.person ? this.personName : '');
              this.records?.reset();
              void this.loadRecords();
            }}
          >
            <option value="" .selected=${!this.person}>Choose a person</option>
            ${this.person && !this.people?.state.items.some((person) => person.id === this.person) ? html`<option value=${this.person} .selected=${true}>${this.personName || 'Selected person'}</option>` : nothing}
            ${this.people?.state.items.map((person) => html`<option value=${person.id} .selected=${person.id === this.person}>${person.name}</option>`)}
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
          this.copies
            ? html`<label
                >Episode copy<select
                  aria-label="Episode history copy"
                  .value=${live(this.source)}
                  @change=${(e: Event) => {
                    this.source = (e.target as HTMLSelectElement).value;
                    const copy = this.copies!.state.items.find(
                      (copy) => copy.sourceItemId === this.source,
                    );
                    this.sourceName = copy ? `${copy.connectionName} / ${copy.title}` : '';
                    this.sourceConnection = copy?.connectionName ?? '';
                    this.records?.reset();
                    void this.loadRecords();
                  }}
                >
                  <option value="" .selected=${!this.source}>All copies in this scope</option>
                  ${this.source && !this.copies.state.items.some((copy) => copy.sourceItemId === this.source) ? html`<option value=${this.source} .selected=${true}>${this.sourceName || 'Selected copy'}</option>` : nothing}
                  ${this.copies.state.items.map((copy) => html`<option value=${copy.sourceItemId} .selected=${copy.sourceItemId === this.source}>${copy.connectionName} / ${episodeLabel(copy.seasonNumber, copy.episodeNumber)} / ${copy.title}</option>`)}
                </select></label
              >`
            : nothing
        }
      </div>
      ${this.copies ? html`<listing-pagination label="Episode copies" singularLabel="Episode copy" .listing=${this.copies} .revision=${revision}></listing-pagination>` : nothing}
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
                .revision=${revision}
              ></listing-pagination>`
          : nothing
      }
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
      ${this.records ? html`<listing-pagination label="Playback records" singularLabel="Playback record" .listing=${this.records} .revision=${revision}></listing-pagination>` : nothing}
    </section>`;
  }
}
customElements.define('tv-playback-history', TvPlaybackHistory);
