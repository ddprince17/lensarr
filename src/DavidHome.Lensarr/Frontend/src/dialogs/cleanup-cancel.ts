import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';

export class CleanupCancel extends ControllerView<CleanupController> {
  render() {
    const executing = this.controller.state.actionBatch?.status === 'executing';
    return html`<p class="cleanup-guidance">
        ${
          executing
            ? 'This stops operations that have not started. An operation already started may finish. Files already removed and monitoring changes already applied cannot be undone by stopping the plan.'
            : 'This stops the plan before any further operation can start. Notices already sent cannot be recalled. The plan and its outcomes will move to History.'
        }
      </p>
      <div class="cleanup-dialog-actions">
        <button class="button" @click=${() => this.workspace.closeModal()}>Continue plan</button>
        <button
          class="button"
          ?disabled=${this.workspace.busy}
          @click=${() => this.workspace.run(() => this.controller.cancelBatch())}
        >
          ${this.workspace.busy ? 'Stopping…' : executing ? 'Stop remaining work' : 'Cancel plan'}
        </button>
      </div>`;
  }
}
customElements.define('cleanup-cancel', CleanupCancel);
