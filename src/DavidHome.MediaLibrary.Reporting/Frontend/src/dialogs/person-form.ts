import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';

import '../components/person-accounts';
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
        ${field(
          'Allowed library IDs',
          p.allowedLibraryIds.join(', '),
          (v) => {
            p.allowedLibraryIds = v
              .split(',')
              .map((x) => x.trim())
              .filter(Boolean);
          },
          'text',
          'Use connection:library IDs. An administrator can explicitly use * for all libraries.',
        )}${checkbox('Library access has been confirmed', p.libraryAccessConfirmed, (v) => {
          p.libraryAccessConfirmed = v;
          this.workspace.requestUpdate();
        })}${checkbox('Include this person in removal notices', p.reportEnabled, (v) => {
          p.reportEnabled = v;
          this.workspace.requestUpdate();
        })}
        <div class="notice">
          Only confirmed libraries appear in personalized notices. Confirm platform account links
          before categorizing Seerr requests.
        </div>
        <button class="button primary" ?disabled=${this.workspace.busy}>Save profile</button>
      </form>
      <person-accounts
        .controller=${this.controller}
        .revision=${this.revision}
      ></person-accounts> `;
  }
}
customElements.define('person-form', PersonForm);
