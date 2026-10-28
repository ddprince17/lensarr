import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleDuplicatesController } from '../controllers/people-duplicates-controller';
import { titleCase } from '../utils/formatting';
import { personDuplicateReason } from '../templates/person-duplicate-reason';

export class PersonDuplicateReview extends ControllerView<PeopleDuplicatesController> {
  render() {
    const state = this.controller.state;
    const match = state.review;
    if (!match) return nothing;
    return html`<p class="duplicate-reason duplicate-review-reason">
        ${personDuplicateReason(match)}
      </p>
      <p class="subtitle">
        Confirm that these profiles belong to the same person before combining them.
      </p>
      <fieldset class="duplicate-profile-choices">
        <legend>Choose the profile to keep</legend>
        ${[match.second, match.first].map(
          (profile) =>
            html`<label
              class="duplicate-profile-choice ${state.keepId === profile.id ? 'selected' : ''}"
            >
              <input
                type="radio"
                name="keep-profile"
                value=${profile.id}
                .checked=${state.keepId === profile.id}
                ?disabled=${this.workspace.busy}
                @change=${() => {
                  state.keepId = profile.id;
                }}
              />
              <lens-avatar .name=${profile.name}></lens-avatar>
              <span class="duplicate-choice-details">
                <strong>${profile.name}</strong>
                <span class="muted">${profile.email || 'Profile email not set'}</span>
                <span class="muted text-xs"
                  >${profile.providers.map(titleCase).join(', ') || 'No linked platforms'}</span
                >
                <span class="field-help"
                  >${profile.libraryAccessConfirmed ? 'Library access reviewed' : 'Library access not reviewed'}
                  ·
                  ${profile.reportEnabled ? 'Removal notices enabled' : 'Removal notices disabled'}</span
                >
              </span>
            </label>`,
        )}
      </fieldset>
      <p class="field-help">
        Accounts and viewing history will be combined. The selected profile keeps its name, email,
        library access and notice preferences.
      </p>
      <div class="flex flex-wrap justify-end gap-2 mt-5">
        <button
          class="button"
          ?disabled=${this.workspace.busy}
          @click=${() => this.workspace.closeModal()}
        >
          Cancel
        </button>
        <button
          class="button"
          ?disabled=${this.workspace.busy}
          @click=${() => this.workspace.run(() => this.controller.keepSeparate(match), 'Suggestion dismissed. Profiles will stay separate.')}
        >
          Dismiss suggestion
        </button>
        <button
          class="button primary"
          ?disabled=${this.workspace.busy || !state.keepId}
          @click=${() => this.workspace.run(() => this.controller.combine(), 'Profiles combined.')}
        >
          Combine profiles
        </button>
      </div>`;
  }
}
customElements.define('person-duplicate-review', PersonDuplicateReview);
