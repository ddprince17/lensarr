import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { repeat } from 'lit/directives/repeat.js';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { Candidate } from '../models/candidate';
import { checkbox } from '../templates/checkbox';
import { listingEmpty } from '../templates/listing-empty';
import { icon } from '../templates/icon';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import { date, number, size } from '../utils/formatting';
import './listing-pagination';
import './tv-hierarchy';
import { ControllerView } from './controller-view';

/** Review a bounded page of cleanup results while keeping an explicit cross-page selection. */
export class CleanupCandidates extends ControllerView<CleanupController> {
  private expandedRoots = new Set<string>();
  render() {
    const state = this.controller.state;
    const page = this.controller.candidatePage;
    const eligible = page.items.filter((candidate) => candidate.eligible);
    const selectedOnPage = page.items.filter((candidate) =>
      state.selected.has(candidate.item.key),
    ).length;
    const outsidePage = [...state.selected].filter(
      (key) => !page.items.some((candidate) => candidate.item.key === key.split('~tv~')[0]),
    ).length;
    const limitReached = state.selected.size >= this.controller.selectionLimit;
    return html`<section
      class="card cleanup-candidates"
      aria-label="Cleanup candidates"
      aria-busy=${this.controller.listing.state.loading}
    >
      <div class="toolbar">
        <div class="search-field">
          ${icon('search')}<input
            type="search"
            aria-label="Search cleanup titles"
            placeholder="Search titles or review notes…"
            .value=${state.search}
            @input=${(event: Event) =>
              this.controller.searchCandidates((event.target as HTMLInputElement).value)}
          />
        </div>
        <button
          class="button small"
          aria-pressed=${state.browseTv}
          @click=${() => this.controller.browseTv()}
        >
          Browse TV seasons and episodes
        </button>
        ${checkbox('Show ineligible titles', state.showBlocked, (show) =>
          this.controller.showBlockedCandidates(show),
        )}
        <span class="muted text-xs ml-auto"
          >${this.controller.listing.state.loading ? 'Updating…' : ''}</span
        >
      </div>
      ${state.browseTv ? html`<p class="cleanup-guidance m-4">TV series are shown so you can explore old episodes even when the whole series is excluded. Whole-series and finite selections remain separate.</p>` : nothing}
      <div class="cleanup-selection">
        <div class="cleanup-selection-summary" aria-live="polite">
          <span>${number(state.selected.size)} of ${this.controller.selectionLimit} selected</span>
          <div class="field-help">
            ${this.controller.partialEpisodeCount} finite episodes selected · maximum 200. Whole
            titles keep their separate scope.
          </div>
          <div class="field-help">
            ${outsidePage ? `${number(outsidePage)} selected outside this page. ` : ''}${
              limitReached
                ? 'Selection limit reached. Clear or deselect titles to choose others.'
                : 'Selections stay across pages and searches.'
            }
          </div>
        </div>
        ${
          state.selected.size
            ? html`<button
                class="button small"
                @click=${() => {
                  state.selected = new Set();
                }}
              >
                Clear selection
              </button>`
            : nothing
        }
        <button
          class="button primary"
          ?disabled=${!state.selected.size || this.workspace.busy || this.controller.listing.state.loading}
          @click=${() =>
            this.workspace.run(
              () => this.controller.createDraft(),
              'Draft created. Review the plan before preparing notices.',
            )}
        >
          Create draft${icon('arrow')}
        </button>
      </div>
      ${
        page.items.length
          ? html`<div class="table-wrap">
              <table class="cleanup-table" aria-label="Cleanup titles">
                <thead>
                  <tr>
                    <th scope="col">
                      <input
                        type="checkbox"
                        aria-label="Select eligible titles on this page"
                        title="Select eligible titles on this page, up to 200 across all pages"
                        ?disabled=${this.controller.listing.state.loading || !eligible.length || (limitReached && selectedOnPage < eligible.length)}
                        .checked=${live(eligible.length > 0 && selectedOnPage === eligible.length)}
                        .indeterminate=${live(selectedOnPage > 0 && selectedOnPage < eligible.length)}
                        @change=${(event: Event) =>
                          this.controller.selectCandidatePage(
                            (event.target as HTMLInputElement).checked,
                          )}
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
                    (candidate) => this.renderCandidate(candidate, limitReached),
                  )}
                </tbody>
              </table>
            </div>`
          : listingEmpty(
              this.controller.listing,
              state.search.trim()
                ? 'No matching titles'
                : state.showBlocked
                  ? 'No titles in this preview'
                  : 'No titles qualify yet',
              state.search.trim()
                ? 'Try another title, year or review note. Enable “Show ineligible titles” to search excluded titles too.'
                : state.showBlocked
                  ? 'Sync a media server and refresh the preview.'
                  : 'Adjust the policy or show ineligible titles to review why they were excluded.',
              'shield',
            )
      }
      <listing-pagination
        label="Titles"
        .listing=${this.controller.listing}
        .revision=${this.revision}
      ></listing-pagination>
    </section>`;
  }

  private renderCandidate(candidate: Candidate, limitReached: boolean) {
    const item = candidate.item;
    const selected = this.controller.state.selected.has(item.key);
    return html`<tr>
        <td>
          <input
            type="checkbox"
            aria-label=${`Select ${item.title}`}
            ?disabled=${this.controller.listing.state.loading || !candidate.eligible || (limitReached && !selected)}
            .checked=${live(selected)}
            .indeterminate=${live(!selected && [...this.controller.state.selected].some((key) => key.startsWith(item.key + '~tv~')))}
            @change=${(event: Event) =>
              this.controller.selectCandidate(
                candidate,
                (event.target as HTMLInputElement).checked,
              )}
          />
        </td>
        <td>
          <button
            type="button"
            class="title-cell text-left border-0 bg-transparent p-0"
            aria-label=${`View details for ${item.title}`}
            @click=${() => this.controller.media.showMedia(item)}
          >
            <lens-poster title=${item.title} .src=${item.posterUrl ?? ''} compact></lens-poster>
            <div>
              <strong>${item.title}</strong>
              <small
                >${item.kind === 'movie' ? 'Movie' : 'TV series'} ·
                ${candidate.eligible ? 'Eligible for review' : 'Excluded'}</small
              >${
                !candidate.eligible
                  ? html`<div class="candidate-reason">${candidate.reasons.join(' · ')}</div>`
                  : nothing
              }
              ${(candidate.warnings ?? []).map(
                (warning) =>
                  html`<div class="candidate-warning">${icon('info')}<span>${warning}</span></div>`,
              )}
            </div>
          </button>
        </td>
        <td>${date(item.lastPlayedAt)}</td>
        <td>
          ${number(item.recordedPlays)}${
            item.nativeHistoryPlays
              ? html`<small class="muted block"
                  >${item.plays} qualified · ${item.nativeHistoryPlays} native</small
                >`
              : nothing
          }${
            item.providerPlayCount != null
              ? html`<small class="muted block">${item.providerPlayCount} provider counter</small>`
              : nothing
          }
        </td>
        <td>
          ${watchHours(item.watchHours, item.watchTime)}${watchTimeDetails(item.watchTime, true)}
        </td>
        <td>${size(item.estimatedBytes)}</td>
      </tr>
      ${
        item.kind === 'series'
          ? html`<tr class="tv-detail-row">
              <td colspan="6">
                <details
                  @toggle=${(event: Event) => {
                    if ((event.currentTarget as HTMLDetailsElement).open) {
                      this.expandedRoots.add(item.key);
                      this.requestUpdate();
                    }
                  }}
                >
                  <summary>Explore seasons and episodes for ${item.title}</summary>
                  ${this.expandedRoots.has(item.key) ? html`<tv-hierarchy .workspace=${this.workspace} .root=${item} .cleanup=${this.controller} .candidate=${candidate} .revision=${this.revision}></tv-hierarchy>` : nothing}
                </details>
              </td>
            </tr>`
          : nothing
      }`;
  }
}
customElements.define('cleanup-candidates', CleanupCandidates);
