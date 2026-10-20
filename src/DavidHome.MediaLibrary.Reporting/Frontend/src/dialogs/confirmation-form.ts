import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ConfirmationController } from '../controllers/confirmation-controller';
import { field } from '../templates/field';

export class ConfirmationForm extends ControllerView<ConfirmationController> {
  render() {
    const required = this.controller.state.required;
    return html`<p class="subtitle mb-5">${this.controller.state.confirmDescription}</p>
      ${field(
        `Type ${required} to confirm`,
        this.controller.state.confirmation,
        (v) => {
          this.controller.state.confirmation = v;
        },
        'text',
      )}
      <div class="flex justify-end gap-2 mt-5">
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button
        ><button
          class="button ${required === 'DELETE MEDIA' ? 'danger' : 'primary'}"
          ?disabled=${this.workspace.busy || this.controller.state.confirmation !== required}
          @click=${() => {
            if (this.controller.state.confirmAction)
              void this.workspace.run(this.controller.state.confirmAction);
          }}
        >
          ${this.workspace.busy ? 'Working…' : 'Confirm'}
        </button>
      </div>`;
  }
}
customElements.define('confirmation-form', ConfirmationForm);
