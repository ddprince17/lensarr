import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';

export class NoticeRecipientReview extends ControllerView<ReportsController> {
  private reasonLabel(reason: string): string {
    const labels: Record<string, string> = {
      accessChanged: 'current library access changed and must be valid when sending',
      accessStale: 'permission checks are stale',
      accessUnavailable: 'current library access could not be verified',
      currentCaptureRevoked: 'privacy or identity facts changed after preparation',
      emailMismatch: 'the current contact differs from the captured contact',
      frozenSelectionUnauthorized: 'current access does not cover the selected items',
      identityChanged: 'the captured person is no longer the same canonical profile',
      identityUnverified: 'the current identity could not be verified',
      missingEmail: 'there is no usable email address',
      noticesDisabled: 'notices are turned off for this person',
      preferencesChanged: 'current notice preferences changed',
      systemIdentity: 'the profile is a provider system identity',
    };
    return labels[reason] ?? 'current recipient safety checks did not permit sending';
  }

  render() {
    const preparation = this.controller.state.recipientReview;
    if (!preparation) return nothing;
    const summary = preparation.summary;
    const reasons = Object.entries(summary.notNotifiedReasons ?? {});
    const notNotified =
      summary.notNotified ?? summary.heldReview + summary.heldBlocked + summary.excludable;
    return html`<p>
        Send notices to ${summary.total} captured recipients for revision ${preparation.revision}?
      </p>
      <p>
        <strong>${summary.eligible} eligible</strong> will be queued.
        <strong>${notNotified} will not be notified.</strong>
      </p>
      ${
        reasons.length
          ? html`<ul class="list-disc pl-5">
              ${reasons.map(([reason, count]) => html`<li>${count}: ${this.reasonLabel(reason)}</li>`)}
            </ul>`
          : nothing
      }
      ${summary.alreadyPrepared ? html`<p>${summary.alreadyPrepared} already have a delivery record and will not be resent.</p>` : nothing}
      ${summary.existingNeedsReview ? html`<p>${summary.existingNeedsReview} existing deliveries need review and remain unchanged.</p>` : nothing}
      ${preparation.blocker ? html`<p class="notice" role="alert">${preparation.blocker}</p>` : nothing}
      <p>
        Unsafe or unavailable recipients receive no message or private link. Sending notices does
        not authorize cleanup.
      </p>
      <div
        class="flex flex-wrap justify-end gap-2 mt-5"
        style="position: sticky; bottom: -24px; background: var(--surface); padding: 12px 0;"
      >
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button>
        ${preparation.canQueue ? html`<button class="button primary" ?disabled=${this.workspace.busy} @click=${() => this.workspace.run(() => this.controller.sendNotices())}>Send ${summary.eligible} notices</button>` : nothing}
      </div>`;
  }
}
customElements.define('notice-recipient-review', NoticeRecipientReview);
