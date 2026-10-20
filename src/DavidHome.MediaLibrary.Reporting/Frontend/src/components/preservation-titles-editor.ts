import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PreservationTitlesController } from '../controllers/preservation-titles-controller';

export class PreservationTitlesEditor extends ControllerView<PreservationTitlesController> {
  override firstUpdated(): void {
    this.controller.resumeSelection();
  }
  override disconnectedCallback(): void {
    this.controller.cancelPending();
    super.disconnectedCallback();
  }

  render() {
    const state = this.controller.state;
    return html`<section aria-label="Individual preservation titles">
      <p class="field-help">
        Add movies and whole TV series to one preservation rule. These explicit selections stay
        fixed until you edit them.
      </p>
      <preservation-title-picker
        .controller=${this.controller}
        .revision=${this.revision}
      ></preservation-title-picker>
      <div class="title-selection-heading">
        <h3>Selected titles (${state.selected.length})</h3>
        <span class="field-help">Up to ${this.controller.maximumTitles} per rule</span>
        ${state.selected.length ? html`<button type="button" class="button small" ?disabled=${state.selectionLoading} @click=${() => this.controller.resolveSelection(state.selected.map((title) => title.key))}>Refresh selected titles</button>` : nothing}
      </div>
      ${state.selectionLoading ? html`<p class="field-help flex items-center gap-2" role="status"><span class="spinner sync-spinner"></span>Loading saved selections…</p>` : nothing}
      ${state.selectionError ? html`<div class="error" role="alert">${state.selectionError}<button type="button" class="button small" @click=${() => this.controller.resolveSelection(state.selected.map((title) => title.key))}>Retry selected titles</button></div>` : nothing}
      ${
        state.selected.length
          ? html`<ul class="preservation-title-list" aria-label="Selected preservation titles">
              ${state.selected.map(
                (title) =>
                  html`<li>
                    <span
                      ><strong>${title.title}</strong
                      ><small class="block muted"
                        >${title.kind ? `${title.kind === 'series' ? 'TV series' : 'Movie'} · ` : ''}${title.year ?? 'Year unknown'}${!title.available && !state.selectionLoading ? ' · Unavailable in current library' : ''}</small
                      ></span
                    >
                    <button
                      type="button"
                      class="button small"
                      aria-label=${`Remove selected title ${title.title}`}
                      ?disabled=${state.selectionLoading}
                      @click=${() => this.controller.removeTitle(title.key)}
                    >
                      Remove
                    </button>
                  </li>`,
              )}
            </ul>`
          : html`<p class="field-help">
              No individual titles selected. Search above and choose Add title, or review an AI
              proposal below.
            </p>`
      }
      <preservation-title-suggestions
        .controller=${this.controller}
        .revision=${this.revision}
      ></preservation-title-suggestions>
    </section>`;
  }
}
customElements.define('preservation-titles-editor', PreservationTitlesEditor);
