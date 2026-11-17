import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';
import { date } from '../utils/formatting';

const reasons: Record<string, string> = {
  eligible: 'Current access verified',
  accessChanged: 'Access changed since preparation; this does not establish a revocation',
  systemIdentity:
    'Proven provider system identity; excluded only when Send notices records the decision',
  missingEmail: 'No usable email; excluded only when Send notices records the decision',
  identityChanged: 'Captured identity changed; review the original obligation separately',
  identityUnverified: 'System identity is not proven; review the original obligation separately',
  accessUnavailable: 'No currently verified library access; review this profile’s access sources',
  accessStale:
    'Previously verified permissions are stale; a successful permission verification is required',
  noticesDisabled:
    'This person is opted out of removal notices; the captured obligation needs separate review',
  frozenSelectionUnauthorized: 'Current access does not cover the complete frozen selection',
};

export class NoticeRecipientReview extends ControllerView<ReportsController> {
  render() {
    const review = this.controller.state.recipientReview;
    if (!review) return nothing;
    return html`<p>
        Revision ${review.revision} captured these recipients ${date(review.capturedAt)}. Review
        their current access before explicitly preparing a new notice revision.
      </p>
      <ul class="my-4">
        ${review.recipients.map(
          (entry) =>
            html`<li class="mb-4">
              <strong>${entry.name}</strong>
              <p>${reasons[entry.reason] ?? 'Review this recipient separately'}</p>
              ${entry.accessChangedAt ? html`<p>Access change recorded ${date(entry.accessChangedAt)}.</p>` : nothing}
              ${entry.reason !== 'systemIdentity' ? html`<p>${entry.authorizedItems} of ${entry.totalItems} planned items currently authorized.</p>` : nothing}
            </li>`,
        )}
      </ul>
      ${
        review.blocker
          ? html`<p class="notice" role="alert">${review.blocker}</p>`
          : html`<p>
              Confirmation keeps the same recipients, selected items, source copies and
              ${review.noticeDays}-day wait. It records your review in Activity Logs. It does not
              queue email, confirm delivery, start waiting or authorize deletion.
            </p>`
      }
      <div class="flex flex-wrap justify-end gap-2 mt-5">
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button>
        ${
          review.canPrepare
            ? html`<button
                class="button primary whitespace-normal"
                ?disabled=${this.workspace.busy}
                @click=${() => this.workspace.run(() => this.controller.prepareRecipientRevision())}
              >
                ${this.workspace.busy ? 'Preparing…' : 'Prepare new notice revision'}
              </button>`
            : nothing
        }
      </div>`;
  }
}
customElements.define('notice-recipient-review', NoticeRecipientReview);
