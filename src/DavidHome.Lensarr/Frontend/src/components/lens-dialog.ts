import { html, nothing, type TemplateResult } from 'lit';
import { icon } from '../templates/icon';
import { WorkspaceView } from './workspace-view';

/** Shared dialog frame; each form or detail view is a separate component. */
export class LensDialog extends WorkspaceView {
  static properties = {
    ...WorkspaceView.properties,
    heading: { type: String },
    content: { attribute: false },
  };
  heading = '';
  content: TemplateResult | typeof nothing = nothing;

  override render() {
    return html`<div
      class="modal-backdrop"
      @click=${(event: Event) => {
        if (event.target === event.currentTarget) this.workspace.closeModal();
      }}
    >
      <section
        class="modal ${this.workspace.modal === 'cleanupReview' ? 'modal-cleanup-review' : ''}"
        role="dialog"
        aria-modal="true"
        aria-labelledby="modal-title"
      >
        <div class="modal-header">
          <h2 id="modal-title">${this.heading}</h2>
          <button
            class="icon-button"
            aria-label="Close dialog"
            ?data-modal-focus=${this.workspace.modal === 'cleanupReview'}
            ?disabled=${this.workspace.busy && this.workspace.modal !== 'media' && this.workspace.modal !== 'personActivity'}
            @click=${() => this.workspace.closeModal()}
          >
            ${icon('close')}
          </button>
        </div>
        <div
          class="modal-body ${this.workspace.modal === 'cleanupReview' ? 'modal-body-cleanup-review' : ''}"
        >
          ${this.workspace.error ? html`<div class="error" role="alert">${this.workspace.error}</div>` : nothing}
          ${this.content}
        </div>
      </section>
    </div>`;
  }
}
customElements.define('lens-dialog', LensDialog);
