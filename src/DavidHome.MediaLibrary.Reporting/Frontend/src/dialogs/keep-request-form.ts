import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';

export class KeepRequestForm extends ControllerView<ReportsController> {
  render() {
    return html`<p class="subtitle mb-5">
        Tell the administrator why you'd like to keep
        <strong>${this.controller.state.keepItem?.title}</strong>.
      </p>
      <label for="keep-reason">Your reason</label
      ><textarea
        id="keep-reason"
        .value=${this.controller.state.keepReason}
        @input=${(e: Event) => {
          this.controller.state.keepReason = (e.target as HTMLTextAreaElement).value;
        }}
        placeholder="We're planning to watch this together next month."
      ></textarea>
      <div class="flex justify-end gap-2 mt-5">
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button
        ><button
          class="button primary"
          ?disabled=${this.workspace.busy || this.controller.state.keepReason.length < 3}
          @click=${() =>
            this.workspace.run(
              () => this.controller.submitKeepRequest(),
              'Keep request submitted. The title is protected while awaiting review.',
            )}
        >
          Send keep request
        </button>
      </div>`;
  }
}
customElements.define('keep-request-form', KeepRequestForm);
