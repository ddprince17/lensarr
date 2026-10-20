import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { badge } from '../templates/badge';
import { icon } from '../templates/icon';

import { uid } from '../utils/uid';
export class LocalAccountsPanel extends ControllerView<SettingsController> {
  render() {
    return html`<section class="card">
        <div class="card-header">
          <div>
            <h2>Local accounts</h2>
            <div class="subtitle mt-1">
              Admins manage the workspace. Viewers see their own profile and anonymous library
              totals.
            </div>
          </div>
          <button
            class="button primary"
            @click=${() => {
              this.controller.state.formAccount = {
                id: uid(),
                username: '',
                role: 'viewer',
                personId: null,
                disabled: false,
                password: '',
              };
              void this.workspace.openModal('account');
            }}
          >
            ${icon('plus')}Add account
          </button>
        </div>
        <div class="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Username</th>
                <th>Role</th>
                <th>Linked person</th>
                <th>Status</th>
                <th></th>
              </tr>
            </thead>
            <tbody>
              ${this.controller.state.accounts.map(
                (a) =>
                  html`<tr>
                    <td>${a.username}</td>
                    <td>${badge(a.role)}</td>
                    <td>
                      ${this.controller.people.state.people.find((p) => p.id === a.personId)?.name || 'Not linked'}
                    </td>
                    <td>${a.disabled ? 'Disabled' : 'Enabled'}</td>
                    <td>
                      <button
                        class="button small"
                        @click=${() => {
                          this.controller.state.formAccount = { ...a, password: '' };
                          void this.workspace.openModal('account');
                        }}
                      >
                        Edit
                      </button>
                    </td>
                  </tr>`,
              )}
            </tbody>
          </table>
        </div>
      </section>
      <div class="help-note">
        ${icon('info')}Link a viewer to a person before they can see personal statistics or request
        a title be kept. Passwords use salted PBKDF2 hashes.
      </div>`;
  }
}
customElements.define('local-accounts-panel', LocalAccountsPanel);
