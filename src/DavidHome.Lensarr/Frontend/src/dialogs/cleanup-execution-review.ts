import '../cleanup-review.css';
import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { CleanupReviewChildState } from '../models/cleanup-review-child-state';
import type { CleanupReviewItem } from '../models/cleanup-review-item';
import type { CleanupAction } from '../models/cleanup-action';
import type { MediaFile } from '../models/media-file';
import { cleanupTime } from '../utils/cleanup-time';
import { cleanupActionSummary } from '../utils/cleanup-action-summary';
import { size, titleCase } from '../utils/formatting';

export class CleanupExecutionReview extends ControllerView<CleanupController> {
  override disconnectedCallback() {
    this.controller.cancelReview();
    super.disconnectedCallback();
  }

  private pageControls<T>(
    label: string,
    child: CleanupReviewChildState<T> | undefined,
    previous: () => void,
    next: () => void,
  ) {
    if (!child?.page || (!child.page.hasMore && child.index === 0)) return nothing;
    return html`<div class="cleanup-review-child-pager" aria-label="${label} pages">
      <span>${label} page ${child.index + 1}${child.page.hasMore ? ' · more available' : ''}</span>
      <div>
        <button
          class="button small"
          ?disabled=${child.loading || child.index === 0}
          @click=${previous}
        >
          Previous
        </button>
        <button
          class="button small"
          ?disabled=${child.loading || !child.page.hasMore}
          @click=${next}
        >
          Next
        </button>
      </div>
    </div>`;
  }

  private itemDetails(item: CleanupReviewItem) {
    const state = this.controller.state;
    const actions = state.reviewActions[item.position];
    const episodes = state.reviewEpisodes[item.position];
    const actionRows = actions?.page?.items ?? [];
    const episodeRows = episodes?.page?.items ?? [];
    return html`<div class="cleanup-review-detail" aria-label="Details for ${item.title}">
      ${
        item.episodeCount
          ? html`<section class="cleanup-review-child">
              <h4>Frozen episode membership (${item.episodeCount})</h4>
              ${episodes?.loading && !episodes.page ? html`<p role="status">Loading episode labels…</p>` : nothing}
              ${
                episodeRows.length
                  ? html`<ul>
                      ${episodeRows.map((label) => html`<li>${label}</li>`)}
                    </ul>`
                  : nothing
              }
              ${this.pageControls(
                'Episode membership',
                episodes,
                () => this.controller.previousReviewEpisodes(item.position),
                () => this.controller.nextReviewEpisodes(item.position),
              )}
            </section>`
          : nothing
      }
      ${
        item.actionCount
          ? html`<section class="cleanup-review-child">
              <h4>Exact actions (${item.actionCount})</h4>
              ${actions?.loading && !actions.page ? html`<p role="status">Loading reviewed actions…</p>` : nothing}
              ${actionRows.map((action) => this.actionDetails(item.position, action))}
              ${this.pageControls(
                'Reviewed actions',
                actions,
                () => this.controller.previousReviewActions(item.position),
                () => this.controller.nextReviewActions(item.position),
              )}
            </section>`
          : nothing
      }
    </div>`;
  }

  private actionDetails(itemPosition: number, action: CleanupAction) {
    const state = this.controller.state;
    const key = `${itemPosition}:${action.position}`;
    const files = state.reviewFiles[key];
    return html`<article class="cleanup-review-action">
      <div class="cleanup-review-action-heading">
        <strong>${cleanupActionSummary(action)}</strong>
        <span>through ${action.connectionName} (${titleCase(action.provider)})</span>
      </div>
      ${
        action.fileCount
          ? html`<button
                class="button small"
                ?disabled=${!!files?.loading}
                aria-expanded=${!!files?.page}
                @click=${() => this.controller.toggleReviewFiles(itemPosition, action.position)}
              >
                ${files?.page ? 'Hide file paths' : `Review ${action.fileCount} file path${action.fileCount === 1 ? '' : 's'}`}
              </button>
              ${files?.loading && !files.page ? html`<p role="status">Loading file paths…</p>` : nothing}
              ${
                files?.page
                  ? html`<ul class="cleanup-review-files">
                        ${files.page.items.map(
                          (file: MediaFile) =>
                            html`<li>
                              <span class="tv-file-address">${file.path}</span>
                            </li>`,
                        )}
                      </ul>
                      ${this.pageControls(
                        'Reviewed files',
                        files,
                        () => this.controller.previousReviewFiles(itemPosition, action.position),
                        () => this.controller.nextReviewFiles(itemPosition, action.position),
                      )}`
                  : nothing
              }`
          : nothing
      }
    </article>`;
  }

  private itemRow(item: CleanupReviewItem) {
    const state = this.controller.state;
    const expanded = state.expandedReviewItem === item.position;
    const provisional = state.reviewStatus?.status === 'provisional';
    const stale = !!state.reviewItems?.stale || (!!state.reviewStatus?.stale && !provisional);
    const itemState = stale
      ? item.eligible
        ? 'Previously eligible'
        : 'Previously retained'
      : provisional
        ? item.eligible
          ? 'Provisional: eligible'
          : 'Provisional: retained'
        : item.eligible
          ? 'Eligible'
          : 'Retained';
    return html`<article class="cleanup-review-row" aria-label="${item.title}">
      <div class="cleanup-review-row-heading">
        <div class="cleanup-review-title">
          <h3>${item.title}</h3>
          <span class="tag ${item.eligible && !stale && !provisional ? 'green' : 'amber'}"
            >${itemState}</span
          >
        </div>
        <span class="cleanup-review-scope"
          >${
            item.scopeKind === 'season'
              ? 'Entire verified season'
              : item.scopeKind === 'episode'
                ? 'Selected episode'
                : item.kind === 'series'
                  ? 'Whole TV series'
                  : 'Movie'
          }</span
        >
      </div>
      <p class="cleanup-review-row-meta">
        ${item.fileCount} unique ${item.fileCount === 1 ? 'file' : 'files'} ·
        ${size(item.estimatedBytes)}
      </p>
      ${
        !item.eligible && item.reasons.length
          ? html`<ul class="cleanup-review-reasons">
              ${item.reasons.map((reason) => html`<li>${reason}</li>`)}
            </ul>`
          : nothing
      }
      <button
        class="button small"
        aria-expanded=${expanded}
        aria-label=${expanded ? `Hide review details for ${item.title}` : `Review details for ${item.title}`}
        @click=${() => this.controller.toggleReviewItem(item)}
      >
        ${expanded ? 'Hide details' : `Review ${item.actionCount} action${item.actionCount === 1 ? '' : 's'}${item.episodeCount ? ` and ${item.episodeCount} episode labels` : ''}`}
      </button>
      ${expanded ? this.itemDetails(item) : nothing}
    </article>`;
  }

  private stateMessage(status: NonNullable<CleanupController['state']['reviewStatus']>) {
    if (status.status === 'failed')
      return 'The latest checks could not finish. Any previous rows are stale and cannot be confirmed. Retry checks to try again.';
    if (status.status === 'cancelled')
      return 'Review preparation was cancelled. Any previous rows remain visible as stale, but cannot be confirmed.';
    if (status.status === 'provisional')
      return 'An early check is ready for preview. Final checks will run when the waiting period ends.';
    if (
      status.status === 'scheduled' ||
      status.status === 'queued' ||
      status.status === 'running'
    ) {
      if (status.phase === 'refreshingSources') return 'Checking the selected media servers…';
      if (status.phase === 'checkingScope')
        return 'Checking the selected titles and any protections…';
      if (status.phase === 'checkingOperations') return 'Verifying the planned provider actions…';
      return status.phase
        ? `${titleCase(status.phase)}. You can close this dialog while the checks run.`
        : 'You can close this dialog while the checks run.';
    }
    if (status.stale)
      return 'This review is out of date. Refresh checks to review the latest selection before confirming.';
    if (status.canConfirm)
      return this.workspace.session?.demo
        ? 'Demo mode simulates cleanup. No media server will be contacted.'
        : 'Lensarr will check each selected title’s files and playback on the server before deleting it.';
    return 'The review is not ready to confirm yet. Deletion stays disabled until current checks finish.';
  }

  render() {
    const state = this.controller.state;
    const status = state.reviewStatus;
    const page = state.reviewItems;
    const eligible = status?.eligibleCount ?? 0;
    const demo = !!this.workspace.session?.demo;
    const actionLabel = demo ? 'Simulate reviewed cleanup' : 'Delete all eligible titles';
    const canExecute = this.controller.canConfirmReview;
    const pending =
      state.reviewLoading || status?.status === 'queued' || status?.status === 'running';
    const statusLabel = pending
      ? 'Checking…'
      : status
        ? status.stale
          ? 'Stale review'
          : titleCase(status.status)
        : 'Preparing review';
    const refreshLabel = pending
      ? 'Checks running…'
      : status?.status === 'failed'
        ? 'Retry checks'
        : 'Refresh checks';
    return html`<div
      class="cleanup-review-dialog"
      aria-busy=${state.reviewLoading || state.reviewItemsLoading}
    >
      <section class="cleanup-review-overview" aria-label="Final review status">
        <div class="cleanup-review-overview-heading">
          <div>
            <p class="cleanup-review-count">
              <strong
                >${status ? `${eligible} of ${status.totalCount}` : 'Loading plan scope'}</strong
              ><span>${status?.stale ? 'eligible at last check' : 'currently eligible'}</span>
            </p>
            ${this.controller.state.actionBatch ? html`<p class="cleanup-review-plan-name">${this.controller.state.actionBatch.name}</p>` : nothing}
          </div>
          <span
            class="tag ${canExecute ? 'green' : status?.stale || status?.status === 'failed' ? 'amber' : ''}"
          >
            <span class="cleanup-review-label">
              <span class="cleanup-review-label-sizer" aria-hidden="true">Preparing review</span>
              <span>${statusLabel}</span>
            </span>
          </span>
        </div>
        <p class="cleanup-review-status-copy" role="status">
          ${status ? this.stateMessage(status) : 'The plan review is being queued. You can close this dialog while it prepares.'}
        </p>
        <div class="cleanup-review-facts">
          ${status?.checkedAt ? html`<span>Checked ${cleanupTime(status.checkedAt)}</span>` : nothing}
          ${status?.expiresAt ? html`<span>Review expires ${cleanupTime(status.expiresAt)}</span>` : nothing}
          ${
            status?.status === 'scheduled' && status.eligibleAt
              ? html`<span>Early preparation scheduled ${cleanupTime(status.eligibleAt)}</span>`
              : status?.status === 'provisional' && this.controller.state.actionBatch?.deleteAfter
                ? html`<span
                    >Waiting period ends
                    ${cleanupTime(this.controller.state.actionBatch.deleteAfter)}</span
                  >`
                : nothing
          }
          ${status && status.waitRemainingSeconds > 0 ? html`<span>${Math.ceil(status.waitRemainingSeconds / 60)} minutes remain in the waiting period</span>` : nothing}
        </div>
        <p class="cleanup-review-consequence">
          ${
            demo
              ? 'Confirmation simulates every eligible title across all pages of this plan. Your files stay in place.'
              : 'Confirmation applies to every eligible title across all pages of this plan. Cancelling cannot restore deleted files.'
          }
        </p>
      </section>

      <section class="cleanup-review-list" aria-label="Titles in the cleanup plan">
        <div class="cleanup-review-items" aria-live="polite">
          ${state.reviewItemsLoading && !page ? html`<p class="cleanup-review-empty" role="status">Loading the first title page…</p>` : nothing}
          ${page ? page.items.map((item) => this.itemRow(item)) : nothing}
          ${status?.totalCount === 0 ? html`<p class="cleanup-review-empty">This plan has no frozen titles to review.</p>` : nothing}
          ${status && eligible === 0 && status.totalCount > 0 ? html`<p class="cleanup-review-empty">No titles currently qualify for deletion. The retained reasons are shown with each title.</p>` : nothing}
        </div>
        ${
          page && (page.hasMore || state.reviewItemPageIndex > 0)
            ? html`<nav class="cleanup-review-pager" aria-label="Review title pages">
                <span
                  >Page ${state.reviewItemPageIndex + 1}${page.hasMore ? ' · more titles' : ''} ·
                  ${page.totalCount} titles in this plan</span
                >
                <div>
                  <button
                    class="button small"
                    ?disabled=${state.reviewItemsLoading || state.reviewItemPageIndex === 0}
                    @click=${() => this.controller.previousReviewItems()}
                  >
                    Previous
                  </button>
                  <button
                    class="button small"
                    ?disabled=${state.reviewItemsLoading || !page.hasMore}
                    @click=${() => this.controller.nextReviewItems()}
                  >
                    Next
                  </button>
                </div>
              </nav>`
            : nothing
        }
      </section>

      <section class="cleanup-review-confirmation" aria-label="Confirm cleanup">
        <div class="cleanup-review-confirm-copy">
          <h3>
            ${pending ? 'Checking eligibility…' : canExecute ? (eligible === 1 ? 'Confirm 1 eligible title' : `Confirm all ${eligible} eligible titles`) : 'Confirmation unavailable'}
          </h3>
          <label for="cleanup-delete-confirmation">Type DELETE MEDIA to confirm</label>
          <input
            id="cleanup-delete-confirmation"
            autocomplete="off"
            ?disabled=${!canExecute || this.workspace.busy}
            .value=${state.executionConfirmation}
            @input=${(event: Event) => {
              state.executionConfirmation = (event.target as HTMLInputElement).value;
            }}
          />
        </div>
        <div class="cleanup-review-actions">
          <button
            class="button"
            ?disabled=${this.workspace.busy}
            @click=${() => this.workspace.closeModal()}
          >
            Back to plan
          </button>
          <button
            class="button"
            ?disabled=${pending || this.workspace.busy}
            aria-busy=${pending}
            @click=${() => this.controller.refreshExecutionReview()}
          >
            <span class="cleanup-review-label">
              <span class="cleanup-review-label-sizer" aria-hidden="true">Checks running…</span>
              <span>${refreshLabel}</span>
            </span>
          </button>
          <button
            class=${demo ? 'button primary' : 'button danger'}
            ?disabled=${this.workspace.busy || !canExecute || state.executionConfirmation !== 'DELETE MEDIA'}
            @click=${() => this.workspace.run(() => this.controller.executeBatch())}
          >
            <span class="cleanup-review-label">
              <span class="cleanup-review-label-sizer" aria-hidden="true">${actionLabel}</span>
              <span>${this.workspace.busy ? 'Queuing…' : actionLabel}</span>
            </span>
          </button>
        </div>
      </section>
    </div>`;
  }
}
customElements.define('cleanup-execution-review', CleanupExecutionReview);
