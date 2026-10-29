import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PreservationController } from '../controllers/preservation-controller';
import { field } from '../templates/field';
import { icon } from '../templates/icon';
import { completeExpression, expressionText, ruleExpression } from '../utils/rule-expression';

export class ProtectionForm extends ControllerView<PreservationController> {
  override disconnectedCallback(): void {
    this.controller.cancelPending();
    super.disconnectedCallback();
  }

  private saveDisabledReason(): string {
    const state = this.controller.state;
    if (this.workspace.busy) {
      return 'Wait for the current operation to finish.';
    }
    if (!state.formProtection.name.trim()) {
      return 'Enter a rule name before saving.';
    }
    if (state.formProtection.mode === 'item') {
      if (this.controller.titles.state.selectionLoading) {
        return 'Selected titles are still loading.';
      }
      if (!this.controller.titles.state.selected.length) {
        return 'Add at least one title before saving.';
      }
    } else if (!completeExpression(ruleExpression(state.rule))) {
      return 'Complete the rule conditions before saving.';
    }
    return '';
  }

  render() {
    const state = this.controller.state;
    const p = state.formProtection;
    const expression = ruleExpression(state.rule);
    const saveDisabledReason = this.saveDisabledReason();
    const nameShortcut =
      !p.name.trim() && !this.workspace.busy
        ? html`<button
            type="button"
            class="button small"
            @click=${() => this.querySelector<HTMLInputElement>('#field-rule-name')?.focus()}
          >
            Enter rule name
          </button>`
        : nothing;
    return html`${field(
        'Rule name',
        p.name,
        (name) => {
          state.formProtection = { ...p, name };
        },
        'text',
        'Required before saving.',
        true,
      )}
      <div class="tabs">
        <button
          class="tab ${p.mode === 'item' ? 'active' : ''}"
          @click=${() => {
            state.formProtection = { ...p, mode: 'item' };
          }}
        >
          Individual titles
        </button>
        <button
          class="tab ${p.mode === 'rule' ? 'active' : ''}"
          @click=${() => {
            state.formProtection = { ...p, mode: 'rule' };
          }}
        >
          Metadata rule
        </button>
        <button
          class="tab ${p.mode === 'ai' ? 'active' : ''}"
          @click=${() => {
            state.formProtection = { ...p, mode: 'ai' };
          }}
        >
          AI metadata rule${icon('sparkle')}
        </button>
      </div>
      ${
        p.mode === 'item'
          ? html`<preservation-titles-editor
              .controller=${this.controller.titles}
              .revision=${this.revision}
            ></preservation-titles-editor>`
          : html`${
                p.mode === 'ai'
                  ? html`<div class="field">
                        <label for="rule-prompt">What should be kept?</label
                        ><textarea
                          id="rule-prompt"
                          maxlength="2000"
                          placeholder="Preserve movies for children, especially animated ones."
                          .value=${state.rulePrompt}
                          @input=${(event: Event) => {
                            this.controller.changeRulePrompt(
                              (event.target as HTMLTextAreaElement).value,
                            );
                          }}
                        ></textarea>
                      </div>
                      <p class="field-help">
                        Shares your request and available genres, tags, collections, ratings and
                        library values. Viewing history, people, file paths and credentials are
                        excluded.
                      </p>
                      <ai-assistance
                        .controller=${this.controller.manual}
                        .revision=${this.revision}
                        .connected=${html`<button
                            type="button"
                            class="button mb-5"
                            ?disabled=${this.workspace.busy || state.ruleAiLoading || state.rulePrompt.trim().length < 3}
                            @click=${() => this.controller.suggestRule()}
                          >
                            ${icon('sparkle')}Suggest a rule</button
                          >${state.ruleAiLoading ? html`<span class="field-help" role="status">Preparing a rule suggestion…</span><button type="button" class="button small" @click=${() => this.controller.cancelRuleSuggestions()}>Cancel suggestions</button>` : nothing}${state.ruleAiError ? html`<p class="error" role="alert">${state.ruleAiError}</p>` : nothing}`}
                      ></ai-assistance>
                      ${state.ruleExplanation ? html`<div class="notice">${state.ruleExplanation}${state.ruleUnresolved.length ? html`<strong class="block mt-2">Needs review: ${state.ruleUnresolved.join(', ')}</strong>` : nothing}</div>` : nothing}`
                  : nothing
              }
              <p class="field-help mb-3">
                Search any imported genre, tag, rating, collection or library, or choose a media
                type. Group conditions to control which AND or OR operations are evaluated together.
              </p>
              <rule-condition-group
                .controller=${this.controller}
                .node=${expression}
                .path=${[]}
                .revision=${this.revision}
              ></rule-condition-group>
              <div class="rule-expression-summary" role="status">
                <strong>Preserve titles matching</strong>
                <p>${expressionText(expression, state.vocabulary)}</p>
              </div>
              <button
                class="button"
                ?disabled=${this.workspace.busy || !completeExpression(expression)}
                @click=${() => this.workspace.run(() => this.controller.previewRule(), 'Rule preview refreshed.')}
              >
                Preview matching titles
              </button>
              <div class="field-help mt-3">
                ${state.rulePreviewed ? `${state.ruleMatches.length} titles in the current preview` : 'Preview the current conditions to see which titles will be preserved.'}
              </div>
              <div class="chips max-h-40 overflow-auto">
                ${state.ruleMatches.map((media) => html`<span class="tag green">${media.title}</span>`)}
              </div>`
      }
      ${field(
        'Expiration date',
        p.expiresAt,
        (expiresAt) => {
          state.formProtection = { ...state.formProtection, expiresAt };
        },
        'date',
        'Optional. Leave blank to preserve indefinitely.',
      )}
      ${
        saveDisabledReason
          ? html`<div class="flex flex-wrap items-center justify-end gap-2 mb-3">
              <p id="preservation-save-help" class="field-help m-0" role="status">
                ${saveDisabledReason}
              </p>
              ${nameShortcut}
            </div>`
          : nothing
      }
      <div class="flex justify-end gap-2">
        <button class="button" @click=${() => this.workspace.closeModal()}>Cancel</button>
        <button
          class="button primary"
          ?disabled=${Boolean(saveDisabledReason)}
          aria-describedby=${saveDisabledReason ? 'preservation-save-help' : nothing}
          @click=${() => this.workspace.run(() => this.controller.saveProtection(p), 'Preservation rule saved.')}
        >
          Save reviewed exception
        </button>
      </div>`;
  }
}
customElements.define('protection-form', ProtectionForm);
