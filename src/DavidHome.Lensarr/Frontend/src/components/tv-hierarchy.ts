import './tv-browse-list';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { LightDomElement } from './light-dom-element';
import { TvBrowseController } from '../controllers/tv-browse-controller';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Media } from '../models/media';
import type { TvViewMode } from '../models/tv-view-mode';
import type { TvBrowseRow } from '../models/tv-browse-row';
import { tvViewControl } from '../templates/tv-view-control';

/** A fixed-root browser; ordinary disclosure and detail actions never request selection proof. */
export class TvHierarchy extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    root: { attribute: false },
    cleanup: { attribute: false },
    revision: { type: Number },
    embedded: { type: Boolean },
    scope: { attribute: false },
    onDetails: { attribute: false },
    mode: { state: true },
  };
  workspace!: WorkspaceHost;
  root!: Media;
  cleanup?: CleanupController;
  revision = 0;
  embedded = false;
  scope?: TvBrowseRow | null;
  onDetails?: (row: TvBrowseRow) => void;
  private mode: TvViewMode = 'grouped';
  private signature = '';
  private scopeSignature = '';
  private browse?: TvBrowseController;
  private showFilters = false;
  private historyScope?: TvBrowseRow;
  private showHistory = false;
  private renderRevision = 0;

  protected override updated(_changed: PropertyValues) {
    if (!this.root || !this.workspace) return;
    const signature =
      this.root.key +
      JSON.stringify(this.cleanup?.state.policy) +
      (this.cleanup ? '' : this.workspace.days);
    if (signature !== this.signature) {
      this.signature = signature;
      this.browse?.cancel();
      const host = {
        addController() {},
        requestUpdate: () => this.requestUpdate(),
      } as unknown as WorkspaceHost;
      this.browse = new TvBrowseController(
        host,
        () => ({
          titleKey: this.root.key,
          policy: this.cleanup?.state.policy,
          days: this.cleanup ? undefined : this.workspace.days,
        }),
        12,
      );
      this.browse.state.view = this.mode === 'episodes' ? 'episodes' : 'seasons';
      void this.browse.load();
    }
    const scope = this.scope?.key ?? '';
    if (scope !== this.scopeSignature) {
      this.scopeSignature = scope;
      if (this.scope) void this.history(this.scope);
    }
  }
  override disconnectedCallback() {
    this.browse?.cancel();
    super.disconnectedCallback();
  }
  private changeView(mode: TvViewMode) {
    this.mode = mode;
    void this.browse?.view(mode === 'episodes' ? 'episodes' : 'seasons');
  }
  private async history(row?: TvBrowseRow) {
    await import('./tv-playback-history');
    if (!this.isConnected) return;
    this.historyScope = row;
    this.showHistory = true;
    this.requestUpdate();
  }
  async viewPerson(id: string, name: string) {
    await this.history();
    await this.updateComplete;
    this.querySelector<import('./tv-playback-history').TvPlaybackHistory>(
      'tv-playback-history',
    )?.selectPerson(id, name);
  }
  visibleKeys(): string[] {
    return (
      this.querySelector<import('./tv-browse-list').TvBrowseList>(
        'tv-browse-list',
      )?.visibleKeys() ?? []
    );
  }
  render() {
    const revision = ++this.renderRevision;
    if (!this.browse) return html`<p role="status">Loading seasons…</p>`;
    const browse = this.browse;
    const search = html`<label
      >Search ${browse.state.view}<input
        type="search"
        aria-label=${`Search ${browse.state.view} in ${this.root.title}`}
        .value=${live(browse.state.search)}
        @input=${(event: Event) => browse.search((event.target as HTMLInputElement).value)}
    /></label>`;
    return html`<section
      class="tv-hierarchy tv-browser"
      aria-label=${`Seasons and episodes for ${this.root.title}`}
    >
      ${
        this.embedded
          ? html`<div class="tv-child-toolbar">
              <button
                class="button small"
                aria-expanded=${this.showFilters}
                @click=${() => {
                  this.showFilters = !this.showFilters;
                  this.requestUpdate();
                }}
              >
                Filter seasons</button
              >${this.showFilters ? search : nothing}
            </div>`
          : html`<div class="tv-browser-toolbar">
                ${search}${tvViewControl(this.mode, (mode) => this.changeView(mode), 'TV detail view')}<label
                  >Sort<select
                    aria-label="Sort TV details"
                    .value=${live(browse.state.sort)}
                    @change=${(event: Event) => browse.sort((event.target as HTMLSelectElement).value)}
                  >
                    <option value="title">Title A–Z</option>
                    <option value="recent">Latest activity (all time)</option>
                    <option value="most">Most plays (all time)</option>
                    <option value="least">Fewest plays (all time)</option>
                  </select></label
                ><button class="button small" @click=${() => void this.history()}>
                  Series playback records
                </button>
              </div>
              <p class="tv-browse-caption">
                ${this.workspace.days ? `Last ${this.workspace.days}-day metrics` : 'All recorded history'}
                / ${browse.state.totalCount} matching ${browse.state.view}. Playback records retain
                individual episodes and repeat
                plays.${browse.state.sort !== 'title' ? ' Activity/play rankings use all recorded history.' : nothing}
              </p>`
      }
      <tv-browse-list
        .workspace=${this.workspace}
        .controller=${browse}
        .cleanup=${this.cleanup}
        .grouped=${this.mode === 'grouped'}
        .nested=${true}
        .onDetails=${this.onDetails ?? ((row: TvBrowseRow) => void this.history(row))}
        .revision=${revision}
      ></tv-browse-list>
      ${this.showHistory ? html`<tv-playback-history .workspace=${this.workspace} .root=${this.root} .scope=${this.historyScope} .revision=${revision}></tv-playback-history>` : nothing}
    </section>`;
  }
}
customElements.define('tv-hierarchy', TvHierarchy);
