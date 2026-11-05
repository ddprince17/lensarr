import '../tv-browser.css';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { LightDomElement } from './light-dom-element';
import { TvBrowseController } from '../controllers/tv-browse-controller';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { TvBrowseRow } from '../models/tv-browse-row';
import { date, number, size } from '../utils/formatting';
import { episodeLabel } from '../utils/episode-label';
import './listing-pagination';

/** Compact rows shared by grouped children and global flat pages. Closed descendants are discarded. */
export class TvBrowseList extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    controller: { attribute: false },
    cleanup: { attribute: false },
    grouped: { type: Boolean },
    nested: { type: Boolean },
    revision: { type: Number },
    onDetails: { attribute: false },
  };
  workspace!: WorkspaceHost;
  controller!: TvBrowseController;
  cleanup?: CleanupController;
  grouped = false;
  nested = false;
  revision = 0;
  onDetails?: (row: TvBrowseRow) => void;
  private readonly episodePages = new Map<string, TvBrowseController>();
  private readonly filters = new Set<string>();
  private renderRevision = 0;

  protected override updated(_changed: PropertyValues) {
    const keys = new Set(this.controller?.listing.state.items.map((row) => row.key));
    for (const [key, page] of this.episodePages) {
      if (!keys.has(key) || !this.grouped) {
        page.cancel();
        this.episodePages.delete(key);
        this.filters.delete(key);
      }
    }
    this.dispatchEvent(
      new CustomEvent('tv-visible-rows', {
        detail: this.visibleKeys(),
        bubbles: true,
        composed: true,
      }),
    );
  }
  override disconnectedCallback() {
    this.controller?.cancel();
    for (const page of this.episodePages.values()) page.cancel();
    this.episodePages.clear();
    super.disconnectedCallback();
  }
  visibleKeys(): string[] {
    return [
      ...(this.controller?.listing.state.items.map((row) => row.key) ?? []),
      ...[...this.querySelectorAll<TvBrowseList>('tv-browse-list')].flatMap((list) =>
        list.visibleKeys(),
      ),
    ];
  }
  private toggle(row: TvBrowseRow) {
    const current = this.episodePages.get(row.key);
    if (current) {
      current.cancel();
      this.episodePages.delete(row.key);
      this.filters.delete(row.key);
    } else {
      const host = {
        addController() {},
        requestUpdate: () => this.requestUpdate(),
      } as unknown as WorkspaceHost;
      const page = new TvBrowseController(
        host,
        () => ({
          titleKey: row.rootKey,
          season: row.seasonNumber,
          policy: this.cleanup?.state.policy,
          days: this.cleanup ? undefined : this.workspace.days,
        }),
        12,
      );
      page.state.view = 'episodes';
      this.episodePages.set(row.key, page);
      void page.load();
    }
    this.requestUpdate();
  }
  private async choose(row: TvBrowseRow, selected: boolean) {
    const pending = this.cleanup?.checkTvSelection(row, selected, this.controller.state.revision);
    this.requestUpdate();
    await pending;
    this.requestUpdate();
  }
  private rowTitle(row: TvBrowseRow) {
    return row.kind === 'season'
      ? row.seasonNumber === null
        ? 'Season not provided'
        : row.seasonNumber === 0
          ? 'Specials'
          : `Season ${row.seasonNumber}`
      : `${row.seasonNumber != null && row.episodeNumber != null ? `S${String(row.seasonNumber).padStart(2, '0')}E${String(row.episodeNumber).padStart(2, '0')} ` : ''}${row.item.title.replace(row.rootTitle + ' — ', '').replace(/^S\d+E\d+\s+/, '')}`;
  }
  private unavailable(row: TvBrowseRow) {
    return row.canReviewReason === 'numbering-unavailable'
      ? 'Numbering unavailable'
      : row.canReviewReason === 'selection-limit'
        ? row.episodeCount > 200
          ? 'Over 200 episodes; choose a smaller selection'
          : 'Over 200 source copies; choose individual episodes'
        : '';
  }
  render() {
    if (!this.controller) return nothing;
    const revision = ++this.renderRevision;
    const listing = this.controller.listing,
      state = listing.state;
    return html`<div class="tv-row-list" aria-busy=${state.loading}>
      ${state.loading && !state.items.length ? html`<p class="tv-loading" role="status">Loading ${this.controller.state.view}…</p>` : nothing}
      ${state.items.map((row) => {
        const child = this.episodePages.get(row.key);
        const selected = !!this.cleanup?.tvSelected(row.key);
        const count = this.cleanup?.selectedEpisodes(row.rootKey, row.seasonNumber) ?? 0;
        const checking = !!this.cleanup?.checkingSelection(row.key);
        const reasons = this.cleanup?.selectionIssues.get(row.key) ?? [];
        const unavailable = this.unavailable(row);
        const descriptionId = `scope-${row.key}`;
        return html`<div class="tv-row-group" data-scope=${row.key}>
          <div
            class=${`tv-browser-row ${this.cleanup ? 'tv-selectable' : ''} ${this.grouped && row.kind === 'season' ? 'tv-row-parent' : 'tv-row-leaf'}`}
          >
            ${this.grouped && row.kind === 'season' ? html`<button class="tv-disclosure" aria-label=${`${child ? 'Collapse' : 'Expand'} ${this.rowTitle(row)}`} aria-expanded=${!!child} aria-controls=${`children-${row.key}`} @click=${() => this.toggle(row)}><span aria-hidden="true">${child ? '−' : '+'}</span></button>` : html`<span class="tv-disclosure-space" aria-hidden="true"></span>`}
            ${this.cleanup ? html`<input type="checkbox" aria-label=${row.kind === 'season' ? `Select entire ${this.rowTitle(row)} of ${row.rootTitle}` : `Select ${this.rowTitle(row)} of ${row.rootTitle}`} aria-describedby=${descriptionId} .checked=${live(selected)} .indeterminate=${live(row.kind === 'season' && !selected && count > 0)} ?disabled=${checking || this.workspace.busy || state.loading || (!selected && !row.canReview)} @change=${(event: Event) => void this.choose(row, (event.target as HTMLInputElement).checked)} />` : nothing}
            <div class="tv-row-name">
              <button
                class="tv-title-button"
                @click=${() => this.onDetails?.(row)}
                aria-label=${`View details for ${this.rowTitle(row)} of ${row.rootTitle}`}
              >
                ${this.rowTitle(row)}
              </button>
              ${!this.nested ? html`<span class="tv-row-context">${row.rootTitle}${row.rootYear ? ` (${row.rootYear})` : ''}${row.kind === 'episode' ? ` / ${episodeLabel(row.seasonNumber, row.episodeNumber)}` : ''}</span>` : nothing}
              <span id=${descriptionId} class="tv-row-context"
                >${row.kind === 'season' ? (this.cleanup ? `${selected ? 'Entire season selected' : 'Select entire season'} / ${!selected && count > 0 ? `${number(count)} of ` : ''}${number(row.episodeCount)} ${row.episodeCount === 1 ? 'episode' : 'episodes'}${!selected && count > 0 ? ' selected' : ''}` : `${number(row.episodeCount)} ${row.episodeCount === 1 ? 'episode' : 'episodes'}`) : nothing}${unavailable && this.cleanup ? html`<span class="tv-short-reason">${unavailable}</span>` : nothing}</span
              >
              ${checking ? html`<span role="status" class="tv-selection-state">Checking ${row.kind}…</span>` : nothing}
              ${
                reasons.length
                  ? html`<details class="tv-row-reason">
                      <summary>${reasons[0]}</summary>
                      ${reasons.slice(1).map((reason) => html`<p>${reason}</p>`)}
                    </details>`
                  : nothing
              }
              ${
                reasons[0]?.startsWith('The library changed')
                  ? html`<button
                      class="button small"
                      @click=${async () => {
                        await this.controller.reload();
                        this.cleanup?.selectionIssues.delete(row.key);
                        this.requestUpdate();
                      }}
                    >
                      Reload list
                    </button>`
                  : nothing
              }
            </div>
            <div class="tv-row-facts">
              <span title="Last recorded activity"
                >${row.item.lastPlayedAt ? `Last activity: ${date(row.item.lastPlayedAt)}` : 'No recorded activity'}</span
              ><span
                >${number(row.item.recordedPlays)} recorded
                ${row.item.recordedPlays === 1 ? 'play' : 'plays'}</span
              ><span>${size(row.item.estimatedBytes)}</span>
            </div>
          </div>
          ${
            child
              ? html`<div class="tv-child-rows" id=${`children-${row.key}`}>
                  <div class="tv-child-toolbar">
                    <button
                      class="button small"
                      aria-expanded=${this.filters.has(row.key)}
                      @click=${() => {
                        if (!this.filters.delete(row.key)) this.filters.add(row.key);
                        this.requestUpdate();
                      }}
                    >
                      Filter episodes</button
                    >${this.filters.has(row.key) ? html`<label>Search episodes<input type="search" aria-label=${`Search episodes in ${this.rowTitle(row)}`} .value=${live(child.state.search)} @input=${(event: Event) => child.search((event.target as HTMLInputElement).value)} /></label>` : nothing}
                  </div>
                  <tv-browse-list
                    .workspace=${this.workspace}
                    .controller=${child}
                    .cleanup=${this.cleanup}
                    .nested=${true}
                    .onDetails=${this.onDetails}
                    .revision=${revision}
                  ></tv-browse-list>
                </div>`
              : nothing
          }
        </div>`;
      })}
      ${!state.loading && !state.error && !state.items.length ? html`<p class="tv-empty">${this.controller.state.search ? `No matching ${this.controller.state.view}.` : `No imported ${this.controller.state.view} available.`}</p>` : nothing}
      <listing-pagination
        .listing=${listing}
        label=${this.controller.state.view === 'seasons' ? 'Seasons' : 'Episodes'}
        singularLabel=${this.controller.state.view === 'seasons' ? 'Season' : 'Episode'}
        .revision=${revision}
        .retryable=${!this.controller.state.changed}
        reloadLabel="Reload list"
      ></listing-pagination>
    </div>`;
  }
}
customElements.define('tv-browse-list', TvBrowseList);
