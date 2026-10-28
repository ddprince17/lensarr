import { html, nothing, type TemplateResult } from 'lit';
import { live } from 'lit/directives/live.js';
import { ControllerView } from './controller-view';
import type { ManualAiController } from '../controllers/manual-ai-controller';
import type { ManualAiExport } from '../models/manual-ai-export';

/** A shared provider choice and numbered copy/paste flow for preservation drafts. */
export class AiAssistance extends ControllerView<ManualAiController<unknown>> {
  static properties = { ...ControllerView.properties, connected: { attribute: false } };
  connected: TemplateResult = html``;

  override disconnectedCallback(): void {
    this.controller.suspend();
    super.disconnectedCallback();
  }

  render() {
    const controller = this.controller;
    const state = controller.state;
    return html`<div class="ai-methods" role="group" aria-label="AI assistance method">
        <button
          type="button"
          class="button small"
          aria-pressed=${state.method === 'manual'}
          @click=${() => controller.setMethod('manual')}
        >
          Use another AI
        </button>
        <button
          type="button"
          class="button small"
          aria-pressed=${state.method === 'openai'}
          @click=${() => controller.setMethod('openai')}
        >
          Use connected OpenAI
        </button>
      </div>
      ${state.method === 'openai' ? this.connected : this.renderManual()}`;
  }

  private renderManual() {
    const controller = this.controller;
    const state = controller.state;
    return html`<p class="field-help">
        Use an AI chat or local model you already have access to. No API key is needed in Lensarr.
        Review the response here before saving.
      </p>
      <div class="flex flex-wrap items-center gap-2">
        <button
          type="button"
          class="button"
          ?disabled=${state.busy || state.prompt.trim().length < 3 || state.prompt.length > 2000}
          @click=${() => controller.prepare()}
        >
          ${state.exported ? 'Prepare new prompts' : 'Prepare prompt'}
        </button>
        ${state.busy ? html`<span class="field-help" role="status">${state.exported ? 'Validating the reply…' : 'Preparing prompts…'}</span><button type="button" class="button small" @click=${() => controller.cancel()}>Cancel AI request</button>` : nothing}
      </div>
      ${state.exported ? this.renderExchange(state.exported) : nothing}
      ${state.error ? html`<p class="error mt-3" role="alert">${state.error}</p>` : nothing}`;
  }

  private renderExchange(exported: ManualAiExport) {
    const controller = this.controller;
    const state = controller.state;
    const count = exported.prompts.length;
    if (!count)
      return html`<p class="notice mt-3">
        There are no available movies or TV series to review. Sync a connection and prepare new
        prompts.
      </p>`;
    const complete = state.validatedParts.length === count;
    return html`<div class="manual-ai-exchange">
      ${count > 1 ? this.renderParts(exported) : nothing}
      <ol class="manual-ai-steps">
        <li>
          <h3>Copy the complete prompt</h3>
          <p class="field-help">
            Includes your request, the library context described above, and the required reply
            format.
          </p>
          <button type="button" class="button" @click=${() => controller.copyPrompt()}>
            Copy prompt${count > 1 ? ` for part ${state.part + 1}` : ''}
          </button>
          ${state.copyStatus ? html`<p class="field-help" role="status">${state.copyStatus}</p>` : nothing}
          <details class="manual-ai-preview" .open=${state.copyFallback}>
            <summary>View prompt to copy</summary>
            <textarea
              readonly
              aria-label="Complete AI prompt"
              .value=${exported.prompts[state.part]}
              @focus=${(event: FocusEvent) => (event.target as HTMLTextAreaElement).select()}
            ></textarea>
          </details>
        </li>
        <li>
          <h3>Paste the AI response</h3>
          <label class="field-help"
            >AI response${count > 1 ? ` for part ${state.part + 1}` : ''}
            <textarea
              class="manual-ai-response"
              maxlength="262144"
              spellcheck="false"
              placeholder="Paste the complete JSON reply here…"
              .value=${live(state.responses[state.part] ?? '')}
              @input=${(event: Event) => controller.changeResponse((event.target as HTMLTextAreaElement).value)}
            ></textarea>
          </label>
          <button
            type="button"
            class="button"
            ?disabled=${state.busy || !state.responses[state.part]?.trim() || state.validatedParts.includes(state.part)}
            @click=${() => controller.importResponse()}
          >
            ${state.validatedParts.includes(state.part) ? 'Reply validated' : count > 1 ? 'Validate reply for this part' : 'Review response'}
          </button>
        </li>
      </ol>
      <p class="field-help" role="status">
        ${complete ? 'All replies validated. Review the proposal below.' : `${state.validatedParts.length} of ${count} replies validated.${count > 1 ? ' The full proposal appears after every part is validated.' : ''}`}
      </p>
    </div>`;
  }

  private renderParts(exported: ManualAiExport) {
    const controller = this.controller;
    const state = controller.state;
    const count = exported.prompts.length;
    return html`<div class="manual-ai-parts">
        <label
          >Prompt part
          <select
            aria-label="Prompt part"
            .value=${String(state.part)}
            @change=${(event: Event) => controller.selectPart(Number((event.target as HTMLSelectElement).value))}
          >
            ${exported.prompts.map((_, index) => html`<option value=${index}>Part ${index + 1} of ${count}${state.validatedParts.includes(index) ? ' · Validated' : ''}</option>`)}
          </select>
        </label>
        <div class="flex gap-2">
          <button
            type="button"
            class="button small"
            ?disabled=${state.part === 0}
            @click=${() => controller.selectPart(state.part - 1)}
          >
            Previous part
          </button>
          <button
            type="button"
            class="button small"
            ?disabled=${state.part === count - 1}
            @click=${() => controller.selectPart(state.part + 1)}
          >
            Next part
          </button>
        </div>
      </div>
      <p class="field-help">
        ${exported.catalogCount} titles across ${count} parts. Send each prompt separately,
        preferably in a new chat. Validate every reply to review the complete catalogue.
      </p>`;
  }
}
customElements.define('ai-assistance', AiAssistance);
