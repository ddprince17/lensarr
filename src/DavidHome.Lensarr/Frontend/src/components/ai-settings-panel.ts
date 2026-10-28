import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';

export class AiSettingsPanel extends ControllerView<SettingsController> {
  render() {
    const s = this.controller.state.settings;
    if (!s) return nothing;
    return html`<form
      class="card ai-settings-card"
      @submit=${(e: SubmitEvent) => {
        e.preventDefault();
        void this.workspace.run(() => this.controller.saveSettings());
      }}
    >
      <section class="form-section">
        <div class="flex items-center gap-2">
          <h2>OpenAI rule assistance</h2>
          <span class="tag purple">Optional</span>
        </div>
        <p class="subtitle">
          Connect OpenAI for rule and title suggestions you can review and approve. Copy-and-paste
          AI assistance is also available in preservation rules without this setup.
        </p>
        ${checkbox('Enable OpenAI assistance', s.aiEnabled, (v) => {
          s.aiEnabled = v;
          this.workspace.requestUpdate();
        })}
        <ai-model-picker
          .value=${s.aiModel}
          .required=${s.aiEnabled}
          .disabled=${this.workspace.busy}
          @model-change=${(event: CustomEvent<string>) => {
            s.aiModel = event.detail;
            this.requestUpdate();
          }}
        ></ai-model-picker>
        ${field(
          'OpenAI API key',
          '',
          (v) => {
            s.aiKey = v;
          },
          'password',
          s.hasAiKey
            ? 'Saved. Leave blank to keep the current key.'
            : 'The key stays on the server.',
        )}
        <div class="notice mb-0">
          Only your prompt and available genre, tag, collection, rating, and library values are sent
          to OpenAI. Account information, playback history, file paths, and credentials are
          excluded. Every proposal requires review before saving.
        </div>
      </section>
      <div class="form-section flex justify-end">
        <button class="button primary" ?disabled=${this.workspace.busy}>Save AI settings</button>
      </div>
    </form>`;
  }
}
customElements.define('ai-settings-panel', AiSettingsPanel);
