import './listing-search';
import './listing-pagination';
import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { Batch } from '../models/batch';
import type { Target } from '../models/target';
import { badge } from '../templates/badge';
import { listingEmpty } from '../templates/listing-empty';
import { icon } from '../templates/icon';
import { date, size } from '../utils/formatting';

export class CleanupBatches extends ControllerView<CleanupController> {
  render() {
    const batches = this.controller.batchListing.state.items;
    return html`<listing-search
        label="Search cleanup plans"
        .listing=${this.controller.batchListing}
        .revision=${this.revision}
      ></listing-search>
      ${batches.length ? batches.map((batch) => this.batch(batch)) : html`<section class="card">${listingEmpty(this.controller.batchListing, 'No cleanup plans yet', 'Select eligible titles to create your first reviewed draft.', 'cleanup')}</section>`}
      <listing-pagination
        label="Plans"
        .listing=${this.controller.batchListing}
        .revision=${this.revision}
      ></listing-pagination>`;
  }
  private batch(batch: Batch) {
    return html`<section class="card batch-card">
      <div class="flex justify-between items-start gap-4 flex-wrap">
        <div>
          <div class="flex items-center gap-3">
            <h2>${batch.name}</h2>
            ${badge(batch.status)}
          </div>
          <div class="muted text-xs mt-2">
            Created ${date(batch.createdAt)} · ${batch.targets.length} titles ·
            ${size(batch.targets.reduce((sum, target) => sum + (target.estimatedBytes ?? 0), 0))}
          </div>
          <div class="muted text-xs mt-2">
            ${batch.noticesCompletedAt ? `Notices confirmed ${date(batch.noticesCompletedAt)}` : 'Notices awaiting confirmation'}${batch.deleteAfter ? ` · Earliest deletion ${date(batch.deleteAfter)}` : ''}
          </div>
        </div>
        <div class="flex gap-2 flex-wrap">
          ${this.approveButton(batch)}${this.approvedButtons(batch)}${this.cancelButton(batch)}
        </div>
      </div>
      <details class="batch-targets">
        <summary class="text-xs cursor-pointer">
          Review ${batch.targets.length} planned titles
        </summary>
        ${batch.targets.map((target) => this.target(batch, target))}
      </details>
    </section>`;
  }
  private approveButton(batch: Batch) {
    if (batch.status !== 'draft') return nothing;
    return html`<button
      class="button primary"
      @click=${() => this.workspace.confirm('Approve this deletion plan?', 'This approves the exact titles below for permanent file deletion after notices and the waiting period. Conditions are checked again before execution.', 'APPROVE DELETION', () => this.controller.approveBatch(batch))}
    >
      Approve plan
    </button>`;
  }
  private approvedButtons(batch: Batch) {
    if (batch.status !== 'approved') return nothing;
    return html`<button
        class="button"
        @click=${() => {
          this.controller.reports.selectBatch(batch.id, batch.name);
          location.hash = 'reports';
        }}
      >
        Review notices</button
      >${this.noticeButton(batch)}`;
  }
  private noticeButton(batch: Batch) {
    if (!batch.noticesCompletedAt)
      return html`<button
        class="button"
        @click=${() => this.workspace.confirm('Confirm that notices were sent', 'Confirm this only after the approved plan was communicated to the affected users, using exported notices or another channel. The waiting period starts now.', 'NOTICES SENT', () => this.controller.confirmNotices(batch))}
      >
        Confirm external notices
      </button>`;
    return html`<button
      class="button danger"
      ?disabled=${!batch.deleteAfter || new Date(batch.deleteAfter).getTime() > Date.now()}
      @click=${() => this.workspace.confirm(this.workspace.session!.demo ? 'Simulate this deletion?' : 'Permanently delete these media files?', 'The app refreshes usage, checks active playback, and verifies that the reviewed files still match. A provider deletion permanently removes the files it manages.', 'DELETE MEDIA', () => this.controller.executeBatch(batch))}
    >
      ${icon('cleanup')}${this.workspace.session!.demo ? 'Simulate deletion' : 'Execute deletion'}
    </button>`;
  }
  private cancelButton(batch: Batch) {
    if (!['draft', 'approved'].includes(batch.status)) return nothing;
    return html`<button
      class="button small"
      @click=${() => this.workspace.run(() => this.controller.cancelBatch(batch), 'Batch cancelled.')}
    >
      Cancel plan
    </button>`;
  }
  private target(batch: Batch, target: Target) {
    return html`<div class="batch-target">
      <div>${target.title}<small>${target.result || target.reason}</small></div>
      <div class="flex items-center gap-3 flex-wrap">
        <span class="muted">${size(target.estimatedBytes)}</span
        >${badge(target.status)}${this.outcomeButtons(batch, target)}
      </div>
    </div>`;
  }
  private outcomeButtons(batch: Batch, target: Target) {
    if (target.status !== 'uncertain') return nothing;
    return html`<button
        class="button small"
        @click=${() => this.controller.resolveOutcome(batch.id, target.itemKey, true)}
      >
        Verified removed</button
      ><button
        class="button small"
        @click=${() => this.controller.resolveOutcome(batch.id, target.itemKey, false)}
      >
        Verified retained
      </button>`;
  }
}
customElements.define('cleanup-batches', CleanupBatches);
