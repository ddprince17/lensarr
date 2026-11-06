import { html, nothing } from 'lit';
import type { StartupController } from '../controllers/startup-controller';
import { LightDomElement } from './light-dom-element';

/** Preparation feedback without mounting reporting or operation controls. */
export class StartupStatus extends LightDomElement {
  static properties = {
    controller: { attribute: false },
    compact: { type: Boolean },
    revision: { type: Number },
  };
  controller!: StartupController;
  compact = false;
  revision = 0;

  render() {
    const state = this.controller.state;
    const failed = state?.status === 'failed' || state?.status === 'cancelled';
    const heading = this.controller.error
      ? 'Unable to read preparation status'
      : failed
        ? 'Preparation could not finish'
        : 'Preparing Lensarr';
    return html`<section
      class=${this.compact ? 'notice' : 'card mx-auto my-12 max-w-xl p-6'}
      role=${failed || this.controller.error ? 'alert' : 'status'}
      aria-live="polite"
    >
      ${this.compact ? html`<strong>${heading}</strong>` : html`<h1>${heading}</h1>`}
      ${
        !failed && !this.controller.error
          ? html`<p>
              <span class="spinner" aria-hidden="true"></span>
              ${state?.message || 'Starting Lensarr'}
            </p>`
          : nothing
      }
      <p class="muted">
        ${
          this.controller.error
            ? 'The server may still be preparing. Check its status again.'
            : failed
              ? 'Library features are unavailable. An administrator can check the server logs.'
              : 'This page updates automatically. Library features become available when preparation finishes.'
        }
      </p>
      ${
        state && !failed && !this.controller.error && state.totalSteps > 0
          ? html`<p class="muted text-sm">
              ${state.completedSteps} of ${state.totalSteps} steps complete ·
              ${Math.floor(state.elapsedMilliseconds / 1000)}s elapsed
            </p>`
          : nothing
      }
      <button
        class="button small"
        ?disabled=${this.controller.loading}
        @click=${() => void this.controller.check()}
      >
        Check again
      </button>
    </section>`;
  }
}
customElements.define('startup-status', StartupStatus);
