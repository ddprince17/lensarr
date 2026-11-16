import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';

import '../components/person-accounts';
import '../components/library-access-picker';
export class PersonForm extends ControllerView<PeopleController> {
  render() {
    const p = this.controller.state.formPerson!;
    return html`<form
        @submit=${(e: SubmitEvent) => {
          e.preventDefault();
          void this.workspace.run(() => this.controller.saveProfile(p), 'Profile saved.');
        }}
      >
        <div class="form-grid">
          ${field(
            'Display name',
            p.name,
            (v) => {
              p.name = v;
            },
            'text',
            '',
            true,
          )}${field(
            'Email address',
            p.email,
            (v) => {
              p.email = v;
            },
            'email',
          )}
        </div>
        <library-access-picker
          .controller=${this.controller}
          .revision=${this.revision}
        ></library-access-picker>
        ${checkbox('Include this person in removal notices', p.reportEnabled, (v) => {
          p.reportEnabled = v;
          this.workspace.requestUpdate();
        })}
        <div class="notice">
          Library access controls notice visibility in Lensarr; it does not change Plex or Jellyfin
          permissions. Confirm platform account links before categorizing Seerr requests.
        </div>
        <button
          class="button primary"
          ?disabled=${this.workspace.busy || (this.controller.accessDirty && (this.controller.accessLoading || Boolean(this.controller.accessError) || !this.controller.access))}
        >
          Save profile
        </button>
      </form>
      <person-accounts
        .controller=${this.controller}
        .revision=${this.revision}
      ></person-accounts> `;
  }
}
customElements.define('person-form', PersonForm);
