import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';

export class NoticeRecipientReview extends ControllerView<ReportsController> {
  render() {
    const preparation = this.controller.state.recipientReview;
    if (!preparation) return nothing;
    const summary = preparation.summary;
    return html`<p>Review the current notice preparation for revision ${preparation.revision}.</p>
      <p>
        ${summary.total} captured · ${summary.eligible} eligible · ${summary.heldReview} held for
        review · ${summary.heldBlocked} held for an eligibility issue · ${summary.excludable}
        excluded at send · ${summary.existing} existing.
      </p>
      ${summary.existingNeedsReview ? html`<p>${summary.existingNeedsReview} existing deliveries need review and will not be resent.</p>` : nothing}
      ${preparation.blocker ? html`<p class="notice" role="alert">${preparation.blocker}</p>` : nothing}
      <p>
        Sending queues eligible notices. Held recipients remain unsent; exclusions are not
        notifications. This does not authorize deletion.
      </p>
      <div
        class="flex flex-wrap justify-end gap-2 mt-5"
        style="position: sticky; bottom: -24px; background: var(--surface); padding: 12px 0;"
      >
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button>
        <button
          class="button"
          @click=${() => {
            this.workspace.closeModal();
            requestAnimationFrame(() =>
              document
                .querySelector<HTMLInputElement>(
                  'listing-search input[aria-label="Search recipients"]',
                )
                ?.focus(),
            );
          }}
        >
          Review changes
        </button>
        ${preparation.canQueue && summary.eligible > 0 ? html`<button class="button primary" ?disabled=${this.workspace.busy} @click=${() => this.workspace.run(() => this.controller.sendNotices())}>Send to ${summary.eligible} eligible</button>` : nothing}
      </div>`;
  }
}
customElements.define('notice-recipient-review', NoticeRecipientReview);
