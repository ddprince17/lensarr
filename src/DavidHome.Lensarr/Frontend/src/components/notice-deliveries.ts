import { html, nothing } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { ControllerView } from './controller-view';
import type { ReportsController } from '../controllers/reports-controller';
import { badge } from '../templates/badge';
import { listingEmpty } from '../templates/listing-empty';
import { dateTime } from '../utils/formatting';

/** Current-plan background SMTP progress; reads never trigger delivery. */
export class NoticeDeliveries extends ControllerView<ReportsController> {
  render() {
    const controller = this.controller;
    const summary = controller.state.deliverySummary;
    const review = controller.state.failedReview;
    const timezone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    const busy = this.workspace.busy || this.workspace.session!.demo;
    const retryOpen =
      summary &&
      ['notices', 'waiting'].includes(summary.phase) &&
      (!summary.deleteAfter || Date.now() < Date.parse(summary.deleteAfter)) &&
      controller.state.smtpConfigured;
    return html`<section class="card mt-6" aria-label="Email acceptance">
      <div class="card-header">
        <h2>Email acceptance</h2>
        <span class="muted text-xs">SMTP acceptance does not confirm inbox delivery</span>
      </div>
      ${
        summary
          ? html`<div class="notice" role="status" aria-label="Notice delivery progress">
              <p>
                ${summary.accepted} accepted · ${summary.queued} queued · ${summary.sending} sending
                · ${summary.deferred} retry scheduled · ${summary.failed} failed · ${summary.paused}
                paused · ${summary.uncertain} uncertain · ${summary.excluded} excluded ·
                ${summary.total} total
              </p>
              ${summary.globalNextStartAt ? html`<p>SMTP cooldown until ${dateTime(summary.globalNextStartAt)} (${timezone}).</p>` : nothing}
              ${summary.smtpBusy ? html`<p>Background SMTP submission in progress. You can keep using Lensarr.</p>` : nothing}
              ${summary.deleteAfter ? html`<p>Original waiting deadline: ${dateTime(summary.deleteAfter)} (${timezone}). Retry does not extend it.</p>` : nothing}
              ${summary.uncertain ? html`<p>Uncertain messages may already have been accepted. Review SMTP records; these messages are not eligible for failed-only retry.</p>` : nothing}
              ${
                summary.failed
                  ? html`<button
                      class="button small"
                      ?disabled=${busy || !retryOpen}
                      @click=${() => void this.workspace.run(() => controller.reviewFailed())}
                    >
                      Review failed notices
                    </button>`
                  : nothing
              }
              ${
                controller.state.nextFailedAfter && controller.state.remainingFailedCount
                  ? html`<button
                      class="button small ml-3"
                      ?disabled=${busy || !retryOpen}
                      @click=${() => void this.workspace.run(() => controller.reviewFailed(controller.state.nextFailedAfter))}
                    >
                      Review next ${controller.state.remainingFailedCount} failed notices (up to
                      100)
                    </button>`
                  : nothing
              }
            </div>`
          : nothing
      }
      ${summary?.failed && !retryOpen ? html`<p class="notice">Failed-only retry requires configured email and a plan in Notices or Waiting before its original waiting deadline. No messages were resent.</p>` : nothing}
      ${
        review
          ? html`<section class="notice" aria-label="Failed notice review">
              <h3>Review failed notices</h3>
              <p>
                ${review.eligibleCount} eligible · ${review.blockedCount} blocked ·
                ${review.remainingFailedCount} further failures outside this review.
              </p>
              <p>
                Only eligible recipients listed here will be queued. Original messages, private
                links and the waiting deadline stay unchanged.
              </p>
              <ul>
                ${review.items.map(
                  (item) =>
                    html`<li>
                      <strong>${item.recipientName || 'Captured recipient'}</strong> —
                      ${item.recipient || 'No email address'}:
                      ${item.canRetry ? 'Eligible for failed-only retry' : item.reason || 'Not eligible for retry'}
                    </li>`,
                )}
              </ul>
              <button
                class="button primary"
                ?disabled=${busy || !review.eligibleCount}
                @click=${() => controller.confirmFailedRetry()}
              >
                Retry ${review.eligibleCount} eligible failed notices
              </button>
              <button
                class="button ml-3"
                ?disabled=${busy}
                @click=${() => {
                  controller.state.failedReview = null;
                }}
              >
                Dismiss review
              </button>
              ${
                !review.eligibleCount && review.nextAfterId
                  ? html`<button
                      class="button ml-3"
                      ?disabled=${busy}
                      @click=${() => void this.workspace.run(() => controller.reviewFailed(review.nextAfterId))}
                    >
                      Review next failed notices
                    </button>`
                  : nothing
              }
            </section>`
          : nothing
      }
      <listing-search
        label="Search names, emails or status"
        .listing=${controller.deliveryListing}
        .revision=${this.revision}
      ></listing-search>
      ${
        controller.deliveryListing.state.items.length
          ? html`<div class="table-wrap">
              <table class="deliveries-table" aria-label="Email acceptance">
                <thead>
                  <tr>
                    <th>Recipient</th>
                    <th>Status</th>
                    <th>Attempts</th>
                    <th>Accepted</th>
                    <th>Details</th>
                  </tr>
                </thead>
                <tbody>
                  ${repeat(
                    controller.deliveryListing.state.items,
                    (d) => d.id,
                    (d) =>
                      html`<tr>
                        <td class="whitespace-normal">
                          <strong>${d.recipientName || 'Captured recipient'}</strong>
                          <div class="muted text-xs">${d.recipient || 'No email address'}</div>
                        </td>
                        <td>
                          ${badge(d.status)}${d.status === 'deferred' ? html`<div class="text-xs">Retry scheduled</div>` : nothing}
                        </td>
                        <td>
                          ${d.smtpAttemptCount ?? 'Unknown'} total
                          <div class="muted text-xs">
                            ${d.automaticAttemptCount ?? 'Unknown'} /
                            ${d.automaticAttemptLimit ?? '—'} this cycle
                          </div>
                        </td>
                        <td>${dateTime(d.sentAt)}</td>
                        <td class="whitespace-normal">
                          ${d.status === 'excluded' ? (d.exclusionReason === 'systemIdentity' ? 'Provider system identity; not sent.' : d.exclusionReason === 'missingEmail' ? 'No usable email address; not sent.' : d.error || 'Explicitly excluded; not sent.') : d.error || '—'}
                          ${d.nextAttemptAt ? html`<div>Next attempt: ${dateTime(d.nextAttemptAt)} (${timezone})</div>` : nothing}
                          ${d.status === 'failed' && !d.canRetry ? html`<div>${d.retryMessage || 'Review the captured plan before retrying.'}</div>` : nothing}
                          ${d.status === 'paused' ? html`<div>Waiting for current permission verification. No acceptance or waiting deadline was changed.</div>` : nothing}
                        </td>
                      </tr>`,
                  )}
                </tbody>
              </table>
            </div>`
          : listingEmpty(
              controller.deliveryListing,
              'No matching notice deliveries',
              'Try another name, email or status. Notices appear here after explicit queue preparation.',
              'reports',
            )
      }
      <listing-pagination
        label="Deliveries"
        .listing=${controller.deliveryListing}
        .revision=${this.revision}
      ></listing-pagination>
    </section>`;
  }
}
customElements.define('notice-deliveries', NoticeDeliveries);
