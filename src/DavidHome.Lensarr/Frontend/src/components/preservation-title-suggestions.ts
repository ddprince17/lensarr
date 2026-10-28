import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { ControllerView } from './controller-view';
import type { PreservationTitlesController } from '../controllers/preservation-titles-controller';
import { icon } from '../templates/icon';

/** AI proposals remain separate from the reviewed title set until accepted. */
export class PreservationTitleSuggestions extends ControllerView<PreservationTitlesController> {
  render() {
    const state = this.controller.state;
    return html`<details class="title-ai-section">
      <summary>${icon('sparkle')}Suggest individual titles with AI</summary>
      <p class="field-help mt-3">
        Shares the available movie and TV series titles, years, genres, tags, collections and
        content ratings with your chosen AI. Viewing history, people, file paths and credentials are
        excluded. Review the suggestions before adding them.
      </p>
      <div class="field mt-3">
        <label for="title-preservation-prompt">Which titles should be preserved?</label>
        <textarea
          id="title-preservation-prompt"
          maxlength="2000"
          placeholder="Preserve movies for children, especially animated ones."
          .value=${state.prompt}
          @input=${(event: Event) => this.controller.changePrompt((event.target as HTMLTextAreaElement).value)}
        ></textarea>
      </div>
      <ai-assistance
        .controller=${this.controller.manual}
        .revision=${this.revision}
        .connected=${html`<div class="flex flex-wrap items-center gap-2">
          <button
            type="button"
            class="button"
            ?disabled=${state.aiLoading || state.prompt.trim().length < 3}
            @click=${() => this.controller.suggestTitles()}
          >
            ${icon('sparkle')}Suggest titles
          </button>
          ${state.aiLoading ? html`<span class="field-help flex items-center gap-2" role="status"><span class="spinner sync-spinner"></span>Reviewing the available catalog…</span><button type="button" class="button small" @click=${() => this.controller.cancelSuggestions()}>Cancel suggestions</button>` : nothing}
        </div> `}
      ></ai-assistance>
      ${state.aiError ? html`<p class="error mt-3" role="alert">${state.aiError}</p>` : nothing}
      ${
        state.proposal
          ? html`<section class="title-proposal mt-4" aria-label="AI title suggestions">
              <h3>${state.proposal.items.length} suggested titles</h3>
              <p class="field-help">
                Reviewed ${state.proposal.catalogCount} available titles.
                ${state.proposal.explanation}
              </p>
              ${
                state.proposal.unresolvedTerms.length
                  ? html`<div class="notice mt-3">
                      <strong>Needs review</strong>
                      <ul>
                        ${state.proposal.unresolvedTerms.map((term) => html`<li>${term}</li>`)}
                      </ul>
                    </div>`
                  : nothing
              }
              <ul class="preservation-title-list mt-3">
                ${state.proposal.items.map((suggestion) => {
                  const added = state.selected.some((title) => title.key === suggestion.title.key);
                  return html`<li>
                    <label class="title-suggestion-choice"
                      ><input
                        type="checkbox"
                        aria-label=${`Add suggested title ${suggestion.title.title}`}
                        ?disabled=${added}
                        .checked=${live(added || state.proposalSelection.includes(suggestion.title.key))}
                        @change=${(event: Event) => this.controller.selectSuggestion(suggestion.title.key, (event.target as HTMLInputElement).checked)}
                      />
                      <span
                        ><strong>${suggestion.title.title}</strong
                        ><small class="block muted"
                          >${suggestion.title.year ?? 'Year unknown'} ·
                          ${suggestion.title.kind === 'series' ? 'TV series' : 'Movie'}${added ? ' · Already added' : ''}</small
                        ><span class="field-help block">${suggestion.reason}</span></span
                      ></label
                    >
                  </li>`;
                })}
              </ul>
              ${
                state.proposal.items.length
                  ? html`<div class="mt-3">
                      <button
                        type="button"
                        class="button"
                        ?disabled=${!state.proposalSelection.length || state.selectionLoading}
                        @click=${() => this.controller.addSuggestions()}
                      >
                        Add selected suggestions (${state.proposalSelection.length})
                      </button>
                      <p class="field-help">
                        Your manually selected titles stay in the rule. Save the reviewed exception
                        to apply it.
                      </p>
                    </div>`
                  : html`<p class="field-help">
                      No titles matched this request. Try a more specific prompt or add titles
                      manually.
                    </p>`
              }
            </section>`
          : nothing
      }
    </details>`;
  }
}
customElements.define('preservation-title-suggestions', PreservationTitleSuggestions);
