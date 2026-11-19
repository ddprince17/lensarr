import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';

export class CleanupNoticePlan extends ControllerView<CleanupController> {
  render() {
    const state = this.controller.state;
    const batch = state.actionBatch!;
    const requiresNotices = state.summary?.requireNotices ?? true;
    return html`<form
      @submit=${(event: SubmitEvent) => {
        event.preventDefault();
        void this.workspace.run(() => this.controller.startNotices());
      }}
    >
      <p class="cleanup-guidance">
        Prepare notices for <strong>${batch.targetCount ?? batch.targets.length} titles</strong> in
        ${batch.name}. No deletion or monitoring change is authorized here.
      </p>
      <div class="field mt-5">
        <label for="cleanup-wait-days">Wait after notices (days)</label>
        <input
          id="cleanup-wait-days"
          type="number"
          min="0"
          max="365"
          step="1"
          required
          .value=${String(state.noticeDays)}
          @input=${(event: Event) => {
            state.noticeDays = (event.target as HTMLInputElement).valueAsNumber;
          }}
        />
        <p class="field-help">
          Choose 0–365 days for this plan. The duration is fixed when you prepare notices, so a
          notice promise cannot be silently shortened.
        </p>
      </div>
      <div class="notice mt-4">
        ${
          requiresNotices
            ? 'The clock starts only when every required notice is accepted by the mail server, or you explicitly confirm external delivery. Preparing notices does not start it.'
            : 'Current settings do not require recipient notices. Preparing this plan starts its waiting period immediately.'
        }
      </div>
      <label class="check-label mt-5"
        ><input
          type="checkbox"
          .checked=${state.notifyByEmail}
          ?disabled=${!state.summary?.smtpConfigured || this.workspace.session?.demo}
          @change=${(event: Event) => {
            state.notifyByEmail = (event.target as HTMLInputElement).checked;
          }}
        />Email when this plan is ready for review</label
      >
      <div class="field mt-5">
        <label for="cleanup-ready-email">Send reminder to</label>
        <input
          id="cleanup-ready-email"
          type="email"
          maxlength="254"
          placeholder="you@example.com"
          ?disabled=${!state.notifyByEmail || !state.summary?.smtpConfigured || this.workspace.session?.demo}
          ?required=${state.notifyByEmail}
          .value=${state.readyEmail}
          @input=${(event: Event) => {
            state.readyEmail = (event.target as HTMLInputElement).value;
          }}
        />
        <p class="cleanup-guidance">
          A notification in Lensarr is always available. Email reminders are optional.
        </p>
        ${!state.summary?.smtpConfigured ? html`<p class="cleanup-guidance">Email reminders are unavailable until email is configured. You’ll still be notified in Lensarr. <a href="#settings">Configure email in Settings</a>.</p>` : nothing}
      </div>
      ${state.noticeDays === 0 ? html`<p class="notice mt-4">No additional wait. ${requiresNotices ? 'After all required notices are confirmed' : 'After you prepare this plan'}, this plan becomes Ready for review. You must separately confirm deletion.</p>` : html`<p class="cleanup-guidance mt-5">After the wait, the plan becomes Ready for review. You will review current titles and operations before confirming any file deletion.</p>`}
      <div class="cleanup-dialog-actions">
        <button type="button" class="button" @click=${() => this.workspace.closeModal()}>
          Back to plan
        </button>
        <button
          class="button primary"
          ?disabled=${this.workspace.busy || !Number.isInteger(state.noticeDays) || state.noticeDays < 0 || state.noticeDays > 365}
        >
          ${this.workspace.busy ? 'Preparing…' : requiresNotices ? 'Prepare notices' : 'Start waiting period'}
        </button>
      </div>
    </form>`;
  }
}
customElements.define('cleanup-notice-plan', CleanupNoticePlan);
