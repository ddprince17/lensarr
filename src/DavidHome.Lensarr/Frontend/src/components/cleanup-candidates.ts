import '../tv-browser.css';
import './tv-browse-list';
import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { CleanupPlanConflict } from '../models/cleanup-plan-conflict';
import { checkbox } from '../templates/checkbox';
import { tvViewControl } from '../templates/tv-view-control';
import { icon } from '../templates/icon';
import { number } from '../utils/formatting';
import { ControllerView } from './controller-view';

/** Browse state never rewrites canonical selected targets or frozen certification. */
export class CleanupCandidates extends ControllerView<CleanupController> {
  private visible = new Set<string>();
  private recordVisible(event: CustomEvent<string[]>) {
    if ((event.target as HTMLElement).parentElement?.closest('tv-browse-list')) return;
    const keys = [...new Set(event.detail)];
    if (JSON.stringify(keys) === JSON.stringify([...this.visible])) return;
    this.visible = new Set(keys);
    this.requestUpdate();
  }
  render() {
    const controller = this.controller,
      state = controller.state,
      browse = controller.tvBrowse;
    const resultStatus =
      !browse || browse.listing.state.loading
        ? state.search.trim()
          ? 'Searching…'
          : 'Results updating…'
        : browse.listing.state.error
          ? 'Results unavailable.'
          : `${number(browse.state.totalCount)} ${browse.state.totalCount === 1 ? 'match' : 'matches'}${state.view === 'grouped' ? '' : ` / TV ${state.view}`}.`;
    const hidden = [...state.selected].filter((key) => !this.visible.has(key)).length;
    const whole = [...state.selected].filter((key) => !key.includes('~tv~')).length;
    return html`<section
      class="card cleanup-candidates"
      aria-label="Cleanup candidates"
      aria-busy=${browse?.listing.state.loading ?? true}
      @tv-visible-rows=${(event: CustomEvent<string[]>) => this.recordVisible(event)}
    >
      <div class="toolbar tv-results-toolbar">
        <div class="tv-filter-control tv-search-control">
          <label for="cleanup-search">Search</label>
          <div class="search-field">
            ${icon('search')}<input
              id="cleanup-search"
              type="search"
              aria-label="Search cleanup titles"
              placeholder="Series, season, episode or movie…"
              .value=${live(state.search)}
              @input=${(event: Event) => controller.searchCandidates((event.target as HTMLInputElement).value)}
            />
          </div>
        </div>
        ${tvViewControl(state.view, (view) => void controller.setView(view), 'Cleanup view')}
        <label class="tv-filter-control tv-sort-control"
          ><span>Sort</span
          ><select
            aria-label="Sort cleanup TV"
            .value=${live(browse?.state.sort ?? 'title')}
            @change=${(e: Event) => browse?.sort((e.target as HTMLSelectElement).value)}
          >
            <option value="title">Title A–Z</option>
            <option value="recent">Latest activity (all time)</option>
            <option value="most">Most plays (all time)</option>
            <option value="least">Fewest plays (all time)</option>
          </select></label
        >
        ${checkbox('Show ineligible titles', state.showBlocked, (show) => controller.showBlockedCandidates(show))}
      </div>
      <p class="tv-browse-caption">
        ${resultStatus} Selections are ready to add. Drafts are checked again before
        planning.${browse && browse.state.sort !== 'title' ? ' Activity/play rankings use all recorded history.' : nothing}
        ${state.search ? html`<button class="button small" @click=${() => controller.searchCandidates('')}>Clear search</button>` : nothing}
      </p>
      ${
        state.ownershipConflicts.length
          ? html`<section
              class="cleanup-ownership-conflicts"
              role="alert"
              aria-label="Active plan conflicts"
            >
              <div>
                <h3>These selected scopes already have active plans</h3>
                <p>
                  The draft was not created. Your selection is still here. Remove blocked scopes or
                  refresh their current ownership before creating a draft.
                </p>
              </div>
              <ul>
                ${state.ownershipConflicts.map(
                  (conflict: CleanupPlanConflict) =>
                    html`<li>
                      <span>${controller.selectionTitle(conflict.itemKey)}</span>
                      ${
                        conflict.indexReady && conflict.ownerCount > 0
                          ? html`<span
                              >${number(conflict.ownerCount)}
                              ${conflict.ownerCount === 1 ? 'active plan' : 'active plans'}${conflict.owningPlanName ? ` · ${conflict.owningPlanName}` : ''}</span
                            >`
                          : html`<span>Ownership is still being indexed.</span>`
                      }
                      ${
                        conflict.owningPlanId && conflict.owningPlanName
                          ? html`<a
                              href="#cleanup"
                              @click=${() => controller.openActivePlan({ name: conflict.owningPlanName! })}
                              >Open plan: ${conflict.owningPlanName}</a
                            >`
                          : nothing
                      }
                    </li>`,
                )}
              </ul>
              <button
                class="button small"
                ?disabled=${this.workspace.busy}
                @click=${() => this.workspace.run(() => controller.refreshOwnershipCandidates())}
              >
                Refresh selected scopes
              </button>
            </section>`
          : nothing
      }
      <div class="cleanup-selection">
        <div class="cleanup-selection-summary" aria-live="polite">
          <strong
            >${number(whole)} whole ${whole === 1 ? 'title' : 'titles'} /
            ${number(controller.partialEpisodeCount)} episodes selected</strong
          >
          <span class="field-help"
            >${hidden ? `${number(hidden)} selected targets not shown in this view. ` : ''}Selections
            stay across views, pages and searches.</span
          >
          <details class="selection-review">
            <summary>Review selection (${number(state.selected.size)})</summary>
            <p>
              Select verified titles or finite episode scopes. Selections keep their exact prepared
              membership across pages; overlapping scopes are normalized safely.
            </p>
            <ul>
              ${[...state.selected].map((key) => html`<li><span>${controller.selectionTitle(key)}${controller.selectionIssues.has(key) ? html`<span class="tv-short-reason">${controller.selectionIssues.get(key)![0]}</span>` : nothing}</span><button class="button small" ?disabled=${this.workspace.busy} @click=${() => controller.removeSelection(key)}>Remove</button></li>`)}
            </ul>
          </details>
        </div>
        ${state.selected.size || controller.hasSelectionChecks ? html`<button class="button small" ?disabled=${this.workspace.busy} @click=${() => controller.clearSelection()}>Clear selection</button>` : nothing}
        <button
          class="button primary"
          ?disabled=${!state.selected.size || this.workspace.busy || controller.hasSelectionChecks || controller.hasBlockedSelections}
          @click=${() => this.workspace.run(() => controller.createDraft(), 'Draft created. Review the plan before preparing notices.')}
        >
          Create draft${icon('arrow')}
        </button>
      </div>
      ${browse ? html`<tv-browse-list .workspace=${this.workspace} .controller=${browse} .cleanup=${controller} .grouped=${state.view === 'grouped'} .onDetails=${(row: MediaDiscoveryHit) => void controller.media.showMedia(row.root, row)} .revision=${this.revision}></tv-browse-list>` : html`<p class="tv-loading" role="status">Loading candidates…</p>`}
    </section>`;
  }
}
customElements.define('cleanup-candidates', CleanupCandidates);
