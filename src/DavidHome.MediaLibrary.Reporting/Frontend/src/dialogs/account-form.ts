import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';

export class AccountForm extends ControllerView<SettingsController> {
  render() {
    const a = this.controller.state.formAccount!;
    return html`<form
      @submit=${(e: SubmitEvent) => {
        e.preventDefault();
        void this.workspace.run(() => this.controller.saveAccount(a), 'Account saved.');
      }}
    >
      ${field(
        'Username',
        a.username,
        (v) => {
          a.username = v;
        },
        'text',
        '',
        true,
      )}${field(
        'New password',
        '',
        (v) => {
          a.password = v;
        },
        'password',
        'At least 12 characters. Leave blank to keep an existing password.',
      )}
      <div class="form-grid">
        <div class="field">
          <label for="account-role">Role</label
          ><select
            id="account-role"
            .value=${a.role}
            @change=${(e: Event) => {
              a.role = (e.target as HTMLSelectElement).value;
            }}
          >
            <option value="viewer">Viewer</option>
            <option value="admin">Administrator</option>
          </select>
        </div>
        <div class="field">
          <label for="account-person">Linked person</label
          ><select
            id="account-person"
            .value=${a.personId || ''}
            @change=${(e: Event) => {
              a.personId = (e.target as HTMLSelectElement).value || null;
            }}
          >
            <option value="">Not linked</option>
            ${this.controller.people.state.people.map((p) => html`<option value=${p.id}>${p.name}</option>`)}
          </select>
        </div>
      </div>
      ${checkbox('Disable sign-in for this account', a.disabled, (v) => {
        a.disabled = v;
        this.workspace.requestUpdate();
      })}
      <div class="flex justify-end">
        <button class="button primary" ?disabled=${this.workspace.busy}>Save account</button>
      </div>
    </form>`;
  }
}
customElements.define('account-form', AccountForm);
