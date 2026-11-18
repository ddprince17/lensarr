import { html, nothing } from 'lit';
import { ApiRequestError } from '../models/api-request-error';
import type { KeepBulkDecisionEdit } from '../models/keep-bulk-decision-edit';
import { WorkspaceView } from '../components/workspace-view';

export class KeepBulkDecisionForm extends WorkspaceView {
  static properties = {
    ...WorkspaceView.properties,
    edit: { attribute: false },
    saving: { state: true },
    error: { state: true },
    conflictRemaining: { state: true },
  };

  edit: KeepBulkDecisionEdit | null = null;
  saving = false;
  error = '';
  conflictRemaining: number | null = null;

  private async confirm(): Promise<void> {
    const edit = this.edit;
    if (!edit || this.saving || this.workspace.busy || this.conflictRemaining !== null) return;
    this.saving = true;
    this.error = '';
    const outcome: {
      result?: Awaited<ReturnType<KeepBulkDecisionEdit['onSave']>>;
      failure?: unknown;
      failed: boolean;
    } = { failed: false };
    try {
      await this.workspace.run(async () => {
        try {
          outcome.result = await edit.onSave(edit.requests, edit.decision);
        } catch (error) {
          outcome.failure = error;
          outcome.failed = true;
        }
      });
      if (outcome.failed) {
        if (outcome.failure instanceof ApiRequestError && outcome.failure.status === 409) {
          const remaining = edit.onConflict(outcome.failure.keepDecision?.affectedIds ?? []);
          this.conflictRemaining = remaining;
          this.error = `${outcome.failure.message} Review the refreshed requests before making another decision. No requests were changed.`;
          return;
        }
        this.error =
          outcome.failure instanceof Error
            ? outcome.failure.message
            : 'The selected requests could not be updated. Your selection is still available.';
        return;
      }
      if (outcome.result) {
        edit.onSaved(outcome.result);
        const verb = outcome.result.decision === 'accepted' ? 'kept' : 'declined';
        this.workspace.notify(
          `${outcome.result.changed} keep ${outcome.result.changed === 1 ? 'request' : 'requests'} ${verb}.`,
        );
        this.workspace.closeModal();
      }
    } finally {
      this.saving = false;
    }
  }

  private returnToRequests(): void {
    const focusAfterConflict = this.edit?.focusAfterConflict;
    this.workspace.closeModal();
    window.requestAnimationFrame(() => focusAfterConflict?.());
  }

  render() {
    const edit = this.edit;
    if (!edit) return html``;
    const count = edit.requests.length;
    const accepted = edit.decision === 'accepted';
    const decision = accepted ? 'Keep' : 'Decline';
    const noun = count === 1 ? 'request' : 'requests';
    return html`<div
      class="keep-bulk-decision-form"
      aria-busy=${this.saving || this.workspace.busy}
    >
      ${
        this.conflictRemaining === null
          ? html`<p class="keep-bulk-question">${decision} ${count} selected ${noun}?</p>
              <p class="muted">
                ${
                  accepted
                    ? 'Each pending request will preserve its exact planned scope. This does not confirm deletion.'
                    : 'Each pending request will be declined. Any independent preservation rules, if present, are unchanged.'
                }
              </p>`
          : nothing
      }
      ${this.error ? html`<div class="error keep-bulk-error" role="alert">${this.error}</div>` : nothing}
      ${
        this.conflictRemaining !== null
          ? html`<p class="muted" role="status">
                ${this.conflictRemaining} unaffected
                ${this.conflictRemaining === 1 ? 'request remains' : 'requests remain'} selected.
              </p>
              <div class="keep-decision-actions">
                <button
                  class="button primary"
                  data-modal-focus
                  @click=${() => this.returnToRequests()}
                >
                  Return to requests
                </button>
              </div>`
          : html`<div class="keep-decision-actions">
              <button
                class="button small"
                data-modal-focus
                ?disabled=${this.saving || this.workspace.busy}
                @click=${() => this.workspace.closeModal()}
              >
                Cancel
              </button>
              <button
                class="button primary"
                ?disabled=${this.saving || this.workspace.busy || count < 1 || count > 100}
                @click=${() => void this.confirm()}
              >
                ${this.saving || this.workspace.busy ? 'Saving decisions…' : `${decision} ${count} ${noun}`}
              </button>
            </div>`
      }
    </div>`;
  }
}

customElements.define('keep-bulk-decision-form', KeepBulkDecisionForm);
