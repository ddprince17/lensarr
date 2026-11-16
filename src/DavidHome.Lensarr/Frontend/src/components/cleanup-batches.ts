import './listing-search';
import './listing-pagination';
import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { Batch } from '../models/batch';
import type { Target } from '../models/target';
import { badge } from '../templates/badge';
import { listingEmpty } from '../templates/listing-empty';
import { cleanupTime } from '../utils/cleanup-time';
import { size, titleCase } from '../utils/formatting';

export class CleanupBatches extends ControllerView<CleanupController> {
  static properties = { ...ControllerView.properties, history: { type: Boolean } };
  history = false;

  render() {
    const listing = this.history ? this.controller.historyListing : this.controller.batchListing;
    const scope = this.history ? 'History' : 'Active plans';
    return html`<section aria-label=${scope}>
      <div class="cleanup-plan-toolbar">
        <listing-search
          label=${this.history ? 'Search cleanup history' : 'Search active plans'}
          .listing=${listing}
          .revision=${this.revision}
        ></listing-search>
        <label class="cleanup-filter"
          >${this.history ? 'History outcomes' : 'Plan stage'}
          <select
            aria-label=${this.history ? 'Filter cleanup history' : 'Filter active plans'}
            .value=${this.history ? this.controller.state.historyStatus : this.controller.state.activeStatus}
            @change=${(event: Event) => this.controller.filterPlans(this.history, (event.target as HTMLSelectElement).value)}
          >
            ${
              this.history
                ? html`<option value="history">All history</option>
                    <option value="cancelled">Cancelled</option>
                    <option value="completed">Completed</option>
                    <option value="issues">Needs verification</option>`
                : html`<option value="active">All active plans</option>
                    <option value="ready">Ready for review</option>
                    <option value="draft">Draft</option>
                    <option value="notices">Notices</option>
                    <option value="waiting">Waiting</option>
                    <option value="queued">Queued</option>
                    <option value="executing">Executing</option>`
            }
          </select>
        </label>
      </div>
      ${
        listing.state.items.length
          ? listing.state.items.map((batch) => this.plan(batch))
          : html`<section class="card">
              ${listingEmpty(
                listing,
                listing.searchTerm
                  ? 'No plans match this search'
                  : this.history
                    ? 'No finished cleanup plans yet'
                    : 'No active cleanup plans',
                listing.searchTerm
                  ? 'Try another name or clear the search.'
                  : this.history
                    ? 'Cancelled plans and finished runs appear here with their notice and operation records.'
                    : 'Select cleanup candidates to create a draft.',
                'cleanup',
              )}
            </section>`
      }
      <listing-pagination
        label="Plans"
        singularLabel="Plan"
        .listing=${listing}
        .revision=${this.revision}
      ></listing-pagination>
    </section>`;
  }

  private plan(batch: Batch) {
    const label =
      batch.cancellationRequestedAt && batch.status === 'executing'
        ? 'Stopping remaining work'
        : batch.status === 'ready'
          ? 'Ready for review'
          : titleCase(batch.status);
    return html`<article class="card cleanup-plan" aria-labelledby=${`plan-${batch.id}`}>
      <div class="cleanup-plan-header">
        <div>
          <h2 id=${`plan-${batch.id}`}>${batch.name}</h2>
          <p class="cleanup-plan-meta">
            ${batch.targets.length} titles ·
            ${size(batch.targets.reduce((sum, target) => sum + (target.estimatedBytes ?? 0), 0))}
            ${!this.history ? ` · Created ${cleanupTime(batch.createdAt)}` : ''}
          </p>
        </div>
        <span class="tag ${batch.status === 'ready' ? 'green' : 'amber'}">${label}</span>
      </div>
      ${!this.history ? this.stages(batch) : nothing}
      <div class="cleanup-plan-next">${this.guidance(batch)}</div>
      ${batch.workflowMessage && batch.status !== 'cancelled' ? html`<p class="cleanup-guidance">${batch.workflowMessage}</p>` : nothing}
      ${
        !this.history
          ? html`<div class="cleanup-plan-actions">
              ${this.actions(batch)}
              <button
                class="button"
                ?disabled=${this.workspace.busy || !!batch.cancellationRequestedAt}
                @click=${() => this.controller.openCancellation(batch)}
              >
                ${batch.status === 'executing' ? 'Stop remaining work' : 'Cancel plan'}
              </button>
            </div>`
          : nothing
      }
      ${
        batch.readyEmailError
          ? html`<div class="notice">
              ${batch.readyEmailError}
              ${batch.status === 'ready' && ['failed', 'uncertain'].includes(batch.readyEmailStatus || '') ? html`<button class="button small mt-3" @click=${() => this.controller.retryReadyEmail(batch)}>Retry readiness email</button>` : nothing}
            </div>`
          : nothing
      }
      <details class="cleanup-plan-details">
        <summary>Review ${batch.targets.length} titles and plan records</summary>
        <dl class="cleanup-plan-facts">
          <div>
            <dt>Created</dt>
            <dd>${cleanupTime(batch.createdAt)} by ${batch.createdBy}</dd>
          </div>
          <div>
            <dt>Wait after notices</dt>
            <dd>${batch.noticeDays} days</dd>
          </div>
          <div>
            <dt>Notice stage started</dt>
            <dd>
              ${cleanupTime(batch.noticesStartedAt)}${batch.noticesStartedBy ? ` by ${batch.noticesStartedBy}` : ''}
            </dd>
          </div>
          <div>
            <dt>Waiting period started</dt>
            <dd>${cleanupTime(batch.noticesCompletedAt)}</dd>
          </div>
          <div>
            <dt>Ready for review from</dt>
            <dd>${cleanupTime(batch.deleteAfter)}</dd>
          </div>
          <div>
            <dt>Final execution confirmed</dt>
            <dd>
              ${cleanupTime(batch.executionConfirmedAt)}${batch.executionConfirmedBy ? ` by ${batch.executionConfirmedBy}` : ''}
            </dd>
          </div>
          ${
            batch.cancellationRequestedAt
              ? html`<div>
                  <dt>Cancellation accepted</dt>
                  <dd>
                    ${cleanupTime(batch.cancellationRequestedAt)}${batch.cancelledBy ? ` by ${batch.cancelledBy}` : ''}
                  </dd>
                </div>`
              : nothing
          }
          ${
            batch.readyEmail
              ? html`<div>
                  <dt>Optional readiness email</dt>
                  <dd>
                    ${batch.readyEmail} · ${titleCase(batch.readyEmailStatus || 'not queued')}
                  </dd>
                </div>`
              : nothing
          }
          <div>
            <dt>Removal notices</dt>
            <dd>
              ${batch.noticeAccepted} accepted · ${batch.noticeExcluded ?? 0} excluded ·
              ${batch.noticePending} pending · ${batch.noticeFailed} failed ·
              ${batch.noticeUncertain} need verification
            </dd>
          </div>
        </dl>
        ${batch.targets.map((target) => this.target(batch, target))}
      </details>
    </article>`;
  }

  private stages(batch: Batch) {
    const stages = ['Draft', 'Notices', 'Waiting', 'Ready for review'];
    const current = ['draft', 'notices', 'waiting', 'ready'].indexOf(batch.status);
    return html`<ol class="cleanup-stages" aria-label="Plan progress">
      ${stages.map((stage, index) => html`<li class=${index === current ? 'current' : current > index || current === -1 ? 'complete' : ''} aria-current=${index === current ? 'step' : nothing}><span>${index + 1}</span>${stage}</li>`)}
    </ol>`;
  }

  private guidance(batch: Batch) {
    switch (batch.status) {
      case 'draft':
        return html`<strong>Review the draft, then prepare notices.</strong>
          <p>
            Choose this plan’s waiting period before informing recipients. No file or monitoring
            change is authorized.
          </p>`;
      case 'notices':
        return html`<strong>Waiting period has not started.</strong>
          <p>
            ${batch.noticeAccepted} accepted · ${batch.noticeExcluded ?? 0} explicitly excluded of
            ${batch.noticeRecipientIds.length} captured recipients. The ${batch.noticeDays}-day wait
            starts after every required notice is accepted, or external delivery is explicitly
            confirmed.
          </p>
          ${!batch.noticeRecipientIds.length ? html`<p>No recipients were captured. Review report preferences and library access in <a href="#people">People</a>, or deliver notices externally and confirm them.</p>` : nothing}
          ${!this.controller.state.summary?.smtpConfigured ? html`<p>Email is not configured. <a href="#settings">Configure email in Settings</a>, or export notices and send them yourself.</p>` : nothing}
          ${batch.noticeFailed || batch.noticeUncertain ? html`<p>Review failed or unconfirmed deliveries in Notices. Accepted notices will not be resent automatically.</p>` : nothing}`;
      case 'waiting':
        return html`<strong>Ready for review on ${cleanupTime(batch.deleteAfter)}</strong>
          <p>
            ${batch.noticeDays}-day waiting period, started
            ${cleanupTime(batch.noticesCompletedAt)}. Files remain until a fresh review and explicit
            deletion confirmation.
          </p>`;
      case 'ready':
        return html`<strong>Notice period complete. Your review is due.</strong>
          <p>
            Ready since ${cleanupTime(batch.readyAt)}. Review current checks and exact operations
            before deleting.
          </p>`;
      case 'queued':
        return html`<strong>Queued after your final confirmation.</strong>
          <p>
            Cancellation stops operations that have not started. An operation already started may
            finish.
          </p>`;
      case 'executing':
        return html`<strong
            >${batch.cancellationRequestedAt ? 'Stopping after the current operation.' : 'Checking titles and applying the confirmed operations.'}</strong
          >
          <p>
            Stop remaining work prevents new operations. Files already deleted and monitoring
            changes already applied cannot be undone here.
          </p>`;
      case 'cancelled':
        return html`<strong
            >${batch.targets.some((target) => target.actions.some((action) => action.attemptedAt)) ? 'Plan stopped. Some operations were already started.' : 'Plan cancelled before media operations started.'}</strong
          >
          <p>
            ${batch.targets.some((target) => target.status === 'uncertain') ? 'Some outcomes need verification. Review each file and monitoring result below.' : 'Any notices already sent cannot be recalled.'}
          </p>
          <p>
            Cancelled
            ${cleanupTime(batch.cancellationRequestedAt)}${batch.cancelledBy ? ` by ${batch.cancelledBy}` : ''}.
          </p>`;
      default:
        return html`<strong
            >${batch.targets.some((target) => ['uncertain', 'failed'].includes(target.status)) ? 'Completed with outcomes to review.' : 'Cleanup run finished.'}</strong
          >
          <p>
            Review each title’s file and monitoring outcomes. An uncertain operation requires
            independent verification before any new plan.
          </p>`;
    }
  }

  private actions(batch: Batch) {
    if (batch.status === 'draft')
      return html`<button
        class="button primary"
        @click=${() => this.controller.prepareNotices(batch)}
      >
        Prepare notices
      </button>`;
    if (batch.status === 'notices')
      return html`<button
          class="button primary"
          @click=${() => this.controller.reviewNotices(batch)}
        >
          ${!this.controller.state.summary?.smtpConfigured || this.workspace.session?.demo ? 'Review and export notices' : 'Review and send notices'}
        </button>
        <button
          class="button"
          @click=${() => this.workspace.confirm('Confirm external notices?', 'Confirm this only after the required recipients have received the correct notices outside Lensarr. This starts the captured waiting period and does not authorize deletion.', 'NOTICES SENT', () => this.controller.confirmNotices(batch))}
        >
          Confirm external notices
        </button>`;
    if (batch.status === 'waiting')
      return html`<button class="button" @click=${() => this.controller.reviewNotices(batch)}>
        View notices
      </button>`;
    if (batch.status === 'ready')
      return html`<button
        class="button primary"
        @click=${() => this.controller.openExecutionReview(batch)}
      >
        Review deletion
      </button>`;
    return nothing;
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
customElements.define('cleanup-batches', CleanupBatches);
