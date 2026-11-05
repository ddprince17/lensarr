import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { repeat } from 'lit/directives/repeat.js';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { Candidate } from '../models/candidate';
import type { TvBrowseRow } from '../models/tv-browse-row';
import { checkbox } from '../templates/checkbox';
import { tvViewControl } from '../templates/tv-view-control';
import { listingEmpty } from '../templates/listing-empty';
import { icon } from '../templates/icon';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import { date, number, size } from '../utils/formatting';
import './listing-pagination';
import './tv-hierarchy';
import { ControllerView } from './controller-view';

/** Display controls never rewrite canonical selected scopes or their certification. */
export class CleanupCandidates extends ControllerView<CleanupController> {
  private readonly expandedRoots = new Set<string>();
  private readonly visibleChildren = new Map<string, string[]>();
  private lastView = '';
  protected override updated(_changed: PropertyValues) {
    const state = this.controller.state;
    if (state.view !== this.lastView) {
      this.expandedRoots.clear();
      this.visibleChildren.clear();
      this.lastView = state.view;
    }
    const keys = new Set(this.controller.listing.state.items.map((item) => item.item.key));
    for (const key of this.expandedRoots)
      if (!keys.has(key)) {
        this.expandedRoots.delete(key);
        this.visibleChildren.delete(key);
      }
  }
  private toggle(candidate: Candidate) {
    if (!this.expandedRoots.delete(candidate.item.key)) this.expandedRoots.add(candidate.item.key);
    else this.visibleChildren.delete(candidate.item.key);
    this.requestUpdate();
  }
  private visible(event: CustomEvent<string[]>) {
    const target = event.target as HTMLElement;
    if (target.parentElement?.closest('tv-browse-list')) return;
    const root = target.closest('tv-hierarchy')?.getAttribute('data-root') ?? 'flat';
    const keys = [...new Set(event.detail)];
    if (JSON.stringify(keys) === JSON.stringify(this.visibleChildren.get(root))) return;
    this.visibleChildren.set(root, keys);
    this.requestUpdate();
  }
  render() {
    const controller = this.controller,
      state = controller.state,
      flat = state.view !== 'grouped';
    const page = controller.candidatePage;
    const eligible = page.items.filter((candidate) => candidate.eligible);
    const selectedOnPage = page.items.filter((candidate) =>
      state.selected.has(candidate.item.key),
    ).length;
    const shown = new Set(
      flat
        ? controller.tvBrowse.listing.state.items.map((row) => row.key)
        : [
            ...page.items.map((candidate) => candidate.item.key),
            ...[...this.visibleChildren.values()].flat(),
          ],
    );
    const hidden = [...state.selected].filter((key) => !shown.has(key)).length;
    const whole = [...state.selected].filter((key) => !key.includes('~tv~')).length;
    const loading = flat
      ? controller.tvBrowse.listing.state.loading
      : controller.listing.state.loading;
    const limitReached = state.selected.size >= controller.selectionLimit;
    return html`<section
      class="card cleanup-candidates"
      aria-label="Cleanup candidates"
      aria-busy=${loading}
      @tv-visible-rows=${(event: CustomEvent<string[]>) => this.visible(event)}
    >
      <div class="toolbar tv-results-toolbar">
        <div class="search-field">
          ${icon('search')}<input
            type="search"
            aria-label="Search cleanup titles"
            placeholder=${flat ? `Search TV ${state.view}…` : 'Search titles or review notes…'}
            .value=${live(state.search)}
            @input=${(event: Event) => controller.searchCandidates((event.target as HTMLInputElement).value)}
          />
        </div>
        ${tvViewControl(state.view, (view) => void controller.setView(view), 'Cleanup view')}
        ${
          flat
            ? html`<label
                >Sort<select
                  aria-label="Sort cleanup TV"
                  .value=${live(controller.tvBrowse.state.sort)}
                  @change=${(event: Event) => controller.tvBrowse.sort((event.target as HTMLSelectElement).value)}
                >
                  <option value="title">Title A–Z</option>
                  <option value="recent">Latest activity (all time)</option>
                  <option value="most">Most plays (all time)</option>
                  <option value="least">Fewest plays (all time)</option>
                </select></label
              >`
            : checkbox('Show ineligible titles', state.showBlocked, (show) =>
                controller.showBlockedCandidates(show),
              )
        }
        <span class="muted text-xs ml-auto">${loading ? 'Updating…' : ''}</span>
      </div>
      <p class="tv-browse-caption">
        ${flat ? `TV ${state.view} only / ${number(controller.tvBrowse.state.totalCount)} matching rows. Eligibility is checked when you select an item.` : 'Series remain visible so you can browse their episodes. Whole-series eligibility is shown separately.'}
        ${flat && controller.tvBrowse.state.sort !== 'title' ? 'Activity/play rankings use all recorded history.' : nothing}
      </p>
      <div class="cleanup-selection">
        <div class="cleanup-selection-summary" aria-live="polite">
          <strong
            >${number(whole)} whole ${whole === 1 ? 'title' : 'titles'} /
            ${number(controller.partialEpisodeCount)} episodes selected</strong
          ><span class="field-help"
            >${hidden ? `${number(hidden)} selected ${hidden === 1 ? 'target' : 'targets'} not shown in this view. ` : ''}Selections
            stay across views, pages and searches.</span
          >
          <details class="selection-review">
            <summary>Review selection (${number(state.selected.size)})</summary>
            <p>
              Up to 200 selected titles or finite episodes per plan. Browsing is unrestricted.
              Parent choices require complete verification.
            </p>
            <ul>
              ${[...state.selected].map((key) => html`<li><span>${controller.selectionTitle(key)}</span><button class="button small" ?disabled=${this.workspace.busy} @click=${() => controller.removeSelection(key)}>Remove</button></li>`)}
            </ul>
          </details>
        </div>
        ${state.selected.size || controller.hasSelectionChecks ? html`<button class="button small" ?disabled=${this.workspace.busy} @click=${() => controller.clearSelection()}>Clear selection</button>` : nothing}<button
          class="button primary"
          ?disabled=${!state.selected.size || this.workspace.busy || controller.hasSelectionChecks}
          @click=${() => this.workspace.run(() => controller.createDraft(), 'Draft created. Review the plan before preparing notices.')}
        >
          Create draft${icon('arrow')}
        </button>
      </div>
      ${
        flat
          ? html`<tv-browse-list
              .workspace=${this.workspace}
              .controller=${controller.tvBrowse}
              .cleanup=${controller}
              .onDetails=${(row: TvBrowseRow) => void controller.media.showMedia(row.rootItem, row)}
              .revision=${this.revision}
            ></tv-browse-list>`
          : page.items.length
            ? html`<div class="table-wrap">
                <table class="cleanup-table" aria-label="Cleanup titles">
                  <thead>
                    <tr>
                      <th scope="col">
                        <input
                          type="checkbox"
                          aria-label="Select eligible titles on this page"
                          title="Select eligible whole titles on this page, up to 200"
                          ?disabled=${loading || !eligible.length || (limitReached && selectedOnPage < eligible.length)}
                          .checked=${live(eligible.length > 0 && selectedOnPage === eligible.length)}
                          .indeterminate=${live(selectedOnPage > 0 && selectedOnPage < eligible.length)}
                          @change=${(event: Event) => controller.selectCandidatePage((event.target as HTMLInputElement).checked)}
                        />
                      </th>
                      <th scope="col">Title</th>
                      <th scope="col">Last played</th>
                      <th scope="col">Recorded plays</th>
                      <th scope="col">Watch hours</th>
                      <th scope="col">Size</th>
                    </tr>
                  </thead>
                  <tbody>
                    ${repeat(
                      page.items,
                      (candidate) => candidate.item.key,
                      (candidate) => this.row(candidate, limitReached),
                    )}
                  </tbody>
                </table>
              </div>`
            : listingEmpty(
                controller.listing,
                state.search.trim()
                  ? 'No matching titles'
                  : state.showBlocked
                    ? 'No titles in this preview'
                    : 'No titles qualify yet',
                state.search.trim()
                  ? 'Try another title, year or review note.'
                  : 'Adjust the policy or show ineligible titles to review why they were excluded.',
                'shield',
              )
      }
      ${!flat ? html`<listing-pagination label="Titles" singularLabel="Title" .listing=${controller.listing} .revision=${this.revision}></listing-pagination>` : nothing}
    </section>`;
  }
  private row(candidate: Candidate, limitReached: boolean) {
    const item = candidate.item,
      controller = this.controller;
    const selected = controller.state.selected.has(item.key),
      count = controller.selectedEpisodes(item.key);
    return html`<tr>
        <td>
          <input
            type="checkbox"
            aria-label=${item.kind === 'series' ? `Select whole series ${item.title}` : `Select ${item.title}`}
            ?disabled=${this.workspace.busy || controller.listing.state.loading || (!selected && (!candidate.eligible || limitReached))}
            .checked=${live(selected)}
            .indeterminate=${live(!selected && count > 0)}
            @change=${(event: Event) => controller.selectCandidate(candidate, (event.target as HTMLInputElement).checked)}
          />
        </td>
        <td>
          <div class="media-group-title">
            ${item.kind === 'series' ? html`<button class="tv-disclosure" aria-label=${`${this.expandedRoots.has(item.key) ? 'Collapse' : 'Expand'} seasons in ${item.title}`} aria-expanded=${this.expandedRoots.has(item.key)} aria-controls=${`cleanup-series-${item.key}`} @click=${() => this.toggle(candidate)}><span aria-hidden="true">${this.expandedRoots.has(item.key) ? '−' : '+'}</span></button>` : html`<span class="tv-disclosure-space" aria-hidden="true"></span>`}
            <div>
              <button
                type="button"
                class="title-cell text-left border-0 bg-transparent p-0"
                aria-label=${`View details for ${item.title}`}
                @click=${() => controller.media.showMedia(item)}
              >
                <lens-poster title=${item.title} .src=${item.posterUrl ?? ''} compact></lens-poster>
                <div>
                  <strong>${item.title}</strong
                  ><small
                    >${item.kind === 'movie' ? 'Movie' : selected ? 'Whole series selected' : 'Select whole series'}${count ? ` / ${number(count)} episodes selected` : ''}</small
                  >
                </div>
              </button>
              ${
                !candidate.eligible
                  ? html`<details class="tv-row-reason">
                      <summary>${candidate.reasons[0] || 'Excluded'}</summary>
                      ${candidate.reasons.slice(1).map((reason) => html`<p>${reason}</p>`)}
                    </details>`
                  : nothing
              }${
                (candidate.warnings ?? []).length
                  ? html`<details class="tv-row-reason">
                      <summary>History guidance</summary>
                      ${candidate.warnings!.map((warning) => html`<p>${warning}</p>`)}
                    </details>`
                  : nothing
              }
            </div>
          </div>
        </td>
        <td>${date(item.lastPlayedAt)}</td>
        <td>
          ${number(item.recordedPlays)}${item.nativeHistoryPlays ? html`<small class="muted block">${item.plays} qualified / ${item.nativeHistoryPlays} native</small>` : nothing}${item.providerPlayCount != null ? html`<small class="muted block">${item.providerPlayCount} provider counter</small>` : nothing}
        </td>
        <td>
          ${watchHours(item.watchHours, item.watchTime)}${watchTimeDetails(item.watchTime, true)}
        </td>
        <td>${size(item.estimatedBytes)}</td>
      </tr>
      ${
        this.expandedRoots.has(item.key)
          ? html`<tr class="tv-detail-row">
              <td colspan="6">
                <div id=${`cleanup-series-${item.key}`}>
                  <tv-hierarchy
                    data-root=${item.key}
                    .workspace=${this.workspace}
                    .root=${item}
                    .cleanup=${controller}
                    .embedded=${true}
                    .onDetails=${(row: TvBrowseRow) => void controller.media.showMedia(row.rootItem, row)}
                    .revision=${this.revision}
                  ></tv-hierarchy>
                </div>
              </td>
            </tr>`
          : nothing
      }`;
  }
}
customElements.define('cleanup-candidates', CleanupCandidates);
