import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { repeat } from 'lit/directives/repeat.js';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { Candidate } from '../models/candidate';
import { checkbox } from '../templates/checkbox';
import { empty } from '../templates/empty';
import { icon } from '../templates/icon';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import { date, number, size } from '../utils/formatting';
import { ControllerView } from './controller-view';

/** Review a bounded page of cleanup results while keeping an explicit cross-page selection. */
export class CleanupCandidates extends ControllerView<CleanupController> {
  render() {
    const state = this.controller.state;
    const page = this.controller.candidatePage;
    const eligible = page.items.filter((candidate) => candidate.eligible);
    const selectedOnPage = page.items.filter((candidate) =>
      state.selected.has(candidate.item.key),
    ).length;
    const outsidePage = state.selected.size - selectedOnPage;
    const limitReached = state.selected.size >= this.controller.selectionLimit;
    return html`<section class="card cleanup-candidates" aria-label="Cleanup candidates">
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
        ${checkbox('Show ineligible titles', state.showBlocked, (show) =>
          this.controller.showBlockedCandidates(show),
        )}
        <span class="muted text-xs ml-auto">${number(page.total)} matching titles</span>
      </div>
      <div class="cleanup-selection">
        <div class="cleanup-selection-summary" aria-live="polite">
          <span>${number(state.selected.size)} of ${this.controller.selectionLimit} selected</span>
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
          ?disabled=${!state.selected.size || this.workspace.busy}
          @click=${() =>
            this.workspace.run(
              () => this.controller.createDraft(),
              'Draft batch created. Review and approve it before sending notices.',
            )}
        >
          Create draft${icon('arrow')}
        </button>
      </div>
      ${
        page.items.length
          ? html`<div class="table-wrap">
              <table aria-label="Cleanup titles">
                <thead>
                  <tr>
                    <th scope="col">
                      <input
                        type="checkbox"
                        aria-label="Select eligible titles on this page"
                        title="Select eligible titles on this page, up to 200 across all pages"
                        ?disabled=${!eligible.length || (limitReached && selectedOnPage < eligible.length)}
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
          : empty(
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
      <div class="table-footer cleanup-candidate-footer">
        <span role="status"
          >${page.total ? `${number(page.start)}–${number(page.end)} of ${number(page.total)} titles` : 'No titles'}</span
        >
        <label class="cleanup-page-size">
          Titles per page
          <select
            aria-label="Cleanup titles per page"
            .value=${String(state.pageSize)}
            @change=${(event: Event) =>
              this.controller.changePageSize(Number((event.target as HTMLSelectElement).value))}
          >
            <option value="25">25</option>
            <option value="50">50</option>
            <option value="100">100</option>
          </select>
        </label>
        <nav class="cleanup-pagination" aria-label="Cleanup pagination">
          <button
            class="button small"
            ?disabled=${page.page <= 1 || this.workspace.busy}
            @click=${() => this.controller.changePage(-1)}
          >
            Previous
          </button>
          <span>Page ${number(page.page)} of ${number(page.pageCount)}</span>
          <button
            class="button small"
            ?disabled=${page.page >= page.pageCount || this.workspace.busy}
            @click=${() => this.controller.changePage(1)}
          >
            Next
          </button>
        </nav>
      </div>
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
          ?disabled=${!candidate.eligible || (limitReached && !selected)}
          .checked=${live(selected)}
          @change=${(event: Event) =>
            this.controller.selectCandidate(candidate, (event.target as HTMLInputElement).checked)}
        />
      </td>
      <td>
        <div class="title-cell">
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
        </div>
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
      <td class="cleanup-watch-hours">
        ${watchHours(item.watchHours, item.watchTime)}${watchTimeDetails(item.watchTime)}
      </td>
      <td>${size(item.estimatedBytes)}</td>
    </tr>`;
  }
}
customElements.define('cleanup-candidates', CleanupCandidates);
