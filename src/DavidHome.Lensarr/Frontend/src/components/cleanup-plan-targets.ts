import { cleanupFailureDetail } from '../utils/cleanup-outcome';
import './listing-search';
import './listing-pagination';
import { html, nothing, type PropertyValues } from 'lit';
import { ControllerView } from './controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import { PagedListing } from '../controllers/paged-listing';
import type { Batch } from '../models/batch';
import type { Target } from '../models/target';
import { readCleanupPlanTargets } from '../services/cleanup-plan-records';
import { badge } from '../templates/badge';
import { listingEmpty } from '../templates/listing-empty';

/** Requested frozen records only; shared listing controls own cancellation and stale-response rejection. */
export class CleanupPlanTargets extends ControllerView<CleanupController> {
  static properties = {
    ...ControllerView.properties,
    batch: { attribute: false },
    history: { type: Boolean },
  };
  batch!: Batch;
  history = false;
  private binding = '';
  private renderRevision = 0;
  readonly listing = new PagedListing<Target>(this, (query, signal) =>
    readCleanupPlanTargets(this.batch.id, query, signal),
  );

  protected override willUpdate(_changed: PropertyValues) {
    const binding = JSON.stringify([this.batch.id, this.batch.revision, this.batch.recordsVersion]);
    if (binding === this.binding) return;
    this.binding = binding;
    this.listing.reset();
    const query = new URLSearchParams({ revision: String(this.batch.revision) });
    if (this.batch.recordsVersion) query.set('version', this.batch.recordsVersion);
    void this.listing.load(query);
  }

  override disconnectedCallback() {
    this.listing.cancel();
    super.disconnectedCallback();
  }

  render() {
    const listing = this.listing;
    const revision = ++this.renderRevision;
    return html`<section aria-label="Frozen plan titles" aria-busy=${listing.state.loading}>
      <listing-search
        label="Search plan titles"
        .listing=${listing}
        .revision=${revision}
      ></listing-search>
      ${listing.state.items.length ? listing.state.items.map((target) => this.target(this.batch, target)) : html`<section class="card">${listingEmpty(listing, listing.searchTerm ? 'No plan titles match this search' : 'No title records', listing.searchTerm ? 'Clear the search to review every frozen title.' : 'This plan has no frozen title records.', 'cleanup')}</section>`}
      ${listing.state.error ? html`<button class="button small" @click=${() => this.workspace.run(() => this.controller.refreshBatches())}>Refresh plan</button>` : nothing}
      <listing-pagination
        label="Plan titles"
        singularLabel="Plan title"
        .listing=${listing}
        .revision=${revision}
      ></listing-pagination>
    </section>`;
  }

  private target(batch: Batch, target: Target) {
    return html`<section class="cleanup-target">
      <div class="cleanup-review-item-heading">
        <strong>${target.title}</strong
        >${badge(batch.status === 'executing' && target.status === 'uncertain' ? 'in progress' : this.history && target.status === 'pending' ? 'not started' : target.status)}
      </div>
      <p>
        ${target.result || (batch.status === 'cancelled' && target.status === 'pending' ? 'Not started; this plan is cancelled.' : target.reason)}
      </p>
      ${cleanupFailureDetail(target) ? html`<p class="cleanup-guidance">${cleanupFailureDetail(target)}</p>` : nothing}
      ${
        (target.episodeLabels ?? []).length
          ? html`<details>
              <summary>Frozen episode membership (${target.episodeLabels!.length})</summary>
              <ul>
                ${target.episodeLabels!.map((label) => html`<li>${label}</li>`)}
              </ul>
            </details>`
          : nothing
      }
      ${target.actions.map(
        (action, index) =>
          html`<div class="cleanup-action-result">
            <div>
              <strong
                >${action.kind === 'unmonitor' ? 'Unmonitor' : 'Delete files'} ·
                ${action.connectionName}</strong
              >
              ${badge(batch.status === 'executing' && action.status === 'uncertain' ? 'in progress' : this.history && action.status === 'pending' ? 'not started' : action.status)}
              <p>${action.result || 'No operation was started.'}</p>
            </div>
            ${this.history && action.status === 'uncertain' ? html`<div class="cleanup-plan-actions"><button class="button small" @click=${() => this.controller.resolveAction(batch, target.itemKey, index, true)}>Verified applied</button><button class="button small" @click=${() => this.controller.resolveAction(batch, target.itemKey, index, false)}>Verified not applied</button></div>` : nothing}
          </div>`,
      )}
    </section>`;
  }
}
customElements.define('cleanup-plan-targets', CleanupPlanTargets);
