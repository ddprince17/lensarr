import { html, nothing } from 'lit';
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
      <person-accounts .controller=${this.controller} .revision=${this.revision}></person-accounts>
      ${this.controller.state.directoryLoading ? html`<p class="field-help" role="status">Loading profile destinations…</p>` : nothing}
      ${this.controller.state.directoryError ? html`<div class="error" role="alert">${this.controller.state.directoryError}<button class="button small ml-3" @click=${() => void this.controller.refreshDirectory()}>Retry profiles</button></div>` : nothing}
      ${
        !this.controller.state.directoryLoading &&
        !this.controller.state.directoryError &&
        this.controller.state.people.length > 1
          ? html`<div class="report-section">
              <h3>Merge duplicate profiles</h3>
              <p class="field-help">
                Review both profiles first. Playback and memberships will use the selected
                destination person. Email and library access remain those of the destination
                profile.
              </p>
              <div class="flex items-center gap-2 mt-3">
                <select
                  aria-label="Merge destination"
                  .value=${this.controller.state.mergeTarget}
                  @change=${(e: Event) => {
                    this.controller.state.mergeTarget = (e.target as HTMLSelectElement).value;
                  }}
                >
                  <option value="">Select destination person</option>
                  ${this.controller.state.people.filter((x) => x.id !== p.id).map((x) => html`<option value=${x.id}>${x.name}</option>`)}</select
                ><button
                  class="button"
                  ?disabled=${!this.controller.state.mergeTarget || this.workspace.busy}
                  @click=${() =>
                    this.workspace.run(() => this.controller.mergeProfile(p), 'Profiles merged.')}
                >
                  Merge
                </button>
              </div>
            </div>`
          : nothing
      }`;
  }
}
customElements.define('person-form', PersonForm);
