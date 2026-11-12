import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import { cleanupTime } from '../utils/cleanup-time';
import { size, titleCase } from '../utils/formatting';

export class CleanupExecutionReview extends ControllerView<CleanupController> {
  override disconnectedCallback() {
    this.controller.cancelReview();
    super.disconnectedCallback();
  }

  render() {
    const state = this.controller.state;
    const review = state.executionReview;
    const eligible = review?.items.filter((item) => item.eligible) ?? [];
    const unmonitoring = eligible.some((item) =>
      item.actions.some((action) => action.kind === 'unmonitor'),
    );
    return html`<div aria-busy=${state.reviewLoading}>
      ${state.reviewLoading ? html`<p role="status" class="cleanup-guidance"><span class="spinner"></span>Refreshing source evidence and current eligibility…</p>` : nothing}
      ${
        review
          ? html`
              <div class="cleanup-review-summary">
                <strong
                  >${eligible.length} of ${review.items.length} titles currently eligible</strong
                >
                <span>Checked ${cleanupTime(review.createdAt)}</span>
                <button
                  class="button small"
                  ?disabled=${state.reviewLoading || this.workspace.busy}
                  @click=${() => this.controller.refreshExecutionReview()}
                >
                  Refresh checks
                </button>
              </div>
              <p class="cleanup-guidance">
                Only the eligible titles and exact operations below can be changed. Playback, keep
                requests, preservation, provider health and file identity are checked again during
                execution. A changed destination or operation stops that title.
              </p>
              <div class="cleanup-review-items">
                ${review.items.map(
                  (item) =>
                    html`<section class="cleanup-review-item">
                      <div class="cleanup-review-item-heading">
                        <h3>${item.title}</h3>
                        <span class="tag ${item.eligible ? 'green' : 'amber'}"
                          >${item.eligible ? 'Eligible' : 'Retained'}</span
                        >
                      </div>
                      <p class="cleanup-guidance cleanup-review-item-meta">
                        ${item.scopeKind === 'season' ? 'Entire verified season' : item.scopeKind === 'episode' ? 'Selected episode' : item.kind === 'series' ? 'Whole TV series' : 'Movie'}
                        · ${item.fileCount} unique ${item.fileCount === 1 ? 'file' : 'files'} ·
                        ${size(item.estimatedBytes)}
                      </p>
                      ${
                        (item.episodeLabels ?? []).length
                          ? html`<details>
                              <summary>
                                Frozen episode membership (${item.episodeLabels!.length})
                              </summary>
                              <ul>
                                ${item.episodeLabels!.map((label) => html`<li>${label}</li>`)}
                              </ul>
                            </details>`
                          : nothing
                      }
                      ${
                        item.eligible
                          ? html`<ul class="cleanup-operations">
                                ${item.actions.map(
                                  (action) =>
                                    html`<li>
                                      ${action.kind === 'unmonitor' ? (action.episodeMonitoring ? `Unmonitor ${action.episodeMonitoring.episodeIds.length} exact episodes in` : 'Unmonitor') : 'Permanently delete the reviewed item/files through'}
                                      <strong>${action.connectionName}</strong>
                                      (${titleCase(action.provider)})
                                      ${
                                        (action.files ?? []).length
                                          ? html`<details>
                                              <summary>
                                                Review ${action.files!.length} file/version
                                                ${action.files!.length === 1 ? 'address' : 'addresses'}
                                              </summary>
                                              <ul>
                                                ${action.files!.map((file) => html`<li class="tv-file-address">${file.path}${file.mediaId ? ` · media ${file.mediaId}` : ''}${file.partId ? ` · part ${file.partId}` : ''}</li>`)}
                                              </ul>
                                            </details>`
                                          : nothing
                                      }
                                    </li>`,
                                )}
                              </ul>
                              ${!item.actions.some((action) => action.kind === 'unmonitor') ? html`<p class="cleanup-guidance">Monitoring unchanged.</p>` : nothing}`
                          : html`<ul class="cleanup-operations">
                              ${item.reasons.map((reason) => html`<li>${reason}</li>`)}
                            </ul>`
                      }
                    </section>`,
                )}
              </div>
              ${
                eligible.length
                  ? html`<div class="cleanup-final-boundary">
                      <h3>Permanently delete these media files?</h3>
                      <p class="cleanup-guidance">
                        This permanently removes the listed files and applies the monitoring changes
                        shown above. Files cannot be restored by cancelling this plan.
                      </p>
                      <label for="cleanup-delete-confirmation">Type DELETE MEDIA to confirm</label>
                      <input
                        id="cleanup-delete-confirmation"
                        autocomplete="off"
                        .value=${state.executionConfirmation}
                        @input=${(event: Event) => {
                          state.executionConfirmation = (event.target as HTMLInputElement).value;
                        }}
                      />
                    </div>`
                  : html`<div class="notice">
                      No titles currently qualify for deletion. Review the reasons above or cancel
                      this plan.
                    </div>`
              }
            `
          : !state.reviewLoading
            ? html`<button class="button" @click=${() => this.controller.refreshExecutionReview()}>
                Retry final review
              </button>`
            : nothing
      }
      <div class="cleanup-dialog-actions">
        <button
          class="button"
          ?disabled=${this.workspace.busy}
          @click=${() => this.workspace.closeModal()}
        >
          Back to plan
        </button>
        <button
          class="button danger"
          ?disabled=${this.workspace.busy || state.reviewLoading || !eligible.length || state.executionConfirmation !== 'DELETE MEDIA'}
          @click=${() => this.workspace.run(() => this.controller.executeBatch())}
        >
          ${this.workspace.busy ? 'Queuing…' : this.workspace.session?.demo ? 'Simulate reviewed cleanup' : unmonitoring ? 'Delete files and unmonitor' : 'Delete files'}
        </button>
      </div>
    </div>`;
  }
}
customElements.define('cleanup-execution-review', CleanupExecutionReview);
