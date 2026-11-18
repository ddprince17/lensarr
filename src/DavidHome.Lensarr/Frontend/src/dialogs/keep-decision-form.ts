import { html, nothing } from 'lit';
import type { KeepRequest } from '../models/keep-request';
import { WorkspaceView } from '../components/workspace-view';

export class KeepDecisionForm extends WorkspaceView {
  static properties = {
    ...WorkspaceView.properties,
    request: { attribute: false },
    onSave: { attribute: false },
    answer: { state: true },
    reason: { state: true },
    saving: { state: true },
  };

  request: KeepRequest | null = null;
  onSave: (request: KeepRequest, decision: string, reason: string) => Promise<void> =
    async () => {};
  answer = 'declined';
  reason = '';
  saving = false;

  protected override willUpdate(changedProperties: Map<PropertyKey, unknown>): void {
    if (changedProperties.has('request') && this.request) {
      this.answer = this.request.status === 'accepted' ? 'declined' : 'accepted';
      this.reason = '';
      this.saving = false;
    }
  }

  private async save(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const request = this.request;
    const reason = this.reason.trim();
    if (
      !request ||
      this.saving ||
      this.workspace.busy ||
      reason.length < 3 ||
      reason.length > 1000
    ) {
      return;
    }

    this.saving = true;
    let saved = false;
    try {
      await this.workspace.run(async () => {
        await this.onSave(request, this.answer, reason);
        saved = true;
      });
      if (saved) {
        this.workspace.closeModal();
      }
    } finally {
      this.saving = false;
    }
  }

  render() {
    const request = this.request;
    if (!request) {
      return html``;
    }
    const currentAnswer = request.status === 'accepted' ? 'Keep title' : 'Decline';

    return html`<form
      class="keep-decision-form"
      aria-label=${'Change keep answer for ' + request.itemTitle}
      aria-busy=${this.saving || this.workspace.busy}
      @submit=${(event: SubmitEvent) => void this.save(event)}
    >
      <p class="keep-decision-context">
        <strong>${request.personName || request.personId}</strong> asked to keep
        <strong>${request.itemTitle}</strong>.
      </p>
      <p class="muted text-xs">${request.scopeLabel}</p>
      <p class="muted">Current answer: <strong>${currentAnswer}</strong></p>
      ${
        request.decisionMessage
          ? html`<div class="notice keep-decision-notice">
              <p>${request.decisionMessage}</p>
              ${request.protectionReviewUrl === '#exceptions' ? html`<a href="#exceptions">Review preservation rules</a>` : nothing}
            </div>`
          : nothing
      }
      <label class="block mt-4"
        >New answer<select
          class="input w-full"
          data-modal-focus
          aria-label="New answer"
          .value=${this.answer}
          ?disabled=${this.saving || this.workspace.busy}
          @change=${(event: Event) => {
            this.answer = (event.target as HTMLSelectElement).value;
          }}
        >
          <option value="accepted" ?disabled=${request.status === 'accepted'}>Keep title</option>
          <option value="declined" ?disabled=${request.status === 'declined'}>Decline</option>
        </select></label
      >
      <label class="block mt-4"
        >Reason for changing this answer<textarea
          class="input w-full mt-1"
          rows="4"
          required
          minlength="3"
          maxlength="1000"
          .value=${this.reason}
          ?disabled=${this.saving || this.workspace.busy}
          @input=${(event: Event) => {
            this.reason = (event.target as HTMLTextAreaElement).value;
          }}
        ></textarea>
      </label>
      <p class="keep-decision-consequence">
        This changes only this request’s rule. Other rules and the original waiting period remain.
      </p>
      <div class="keep-decision-actions">
        <button
          class="button small"
          type="submit"
          ?disabled=${this.saving || this.workspace.busy || this.reason.trim().length < 3}
        >
          ${this.saving || this.workspace.busy ? 'Saving answer…' : 'Save answer'}
        </button>
        <button
          class="button small"
          type="button"
          ?disabled=${this.saving || this.workspace.busy}
          @click=${() => this.workspace.closeModal()}
        >
          Cancel
        </button>
      </div>
    </form>`;
  }
}

customElements.define('keep-decision-form', KeepDecisionForm);
