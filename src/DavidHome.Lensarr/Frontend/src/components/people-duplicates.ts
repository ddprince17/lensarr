import { html, nothing } from 'lit';
import type { PeopleDuplicatesController } from '../controllers/people-duplicates-controller';
import { icon } from '../templates/icon';
import { titleCase } from '../utils/formatting';
import { ControllerView } from './controller-view';
import './listing-pagination';
import './listing-search';

export class PeopleDuplicates extends ControllerView<PeopleDuplicatesController> {
  render() {
    const listing = this.controller.listing;
    const state = listing.state;
    if (
      !state.items.length &&
      !state.error &&
      !listing.searchTerm &&
      !state.loading &&
      state.page === 1
    )
      return nothing;
    return html`<details class="card people-duplicates" ?open=${!!state.error}>
      <summary>
        <span>
          <strong
            >${state.error ? 'Duplicate check unavailable' : state.loading && !state.items.length ? 'Checking for duplicate profiles' : 'Possible duplicate profiles'}</strong
          >
          <span class="muted"
            >${state.error ? 'Open this section to retry the check.' : state.loading && !state.items.length ? 'Comparing profile and linked-account email addresses.' : 'Some profiles share an email address. Review them before combining.'}</span
          >
        </span>
        <span class="duplicate-summary-action">Review matches${icon('chevron')}</span>
      </summary>
      <div class="duplicate-results" aria-busy=${state.loading}>
        <button
          class="button small mb-3"
          ?disabled=${state.loading || this.workspace.busy}
          @click=${() => this.controller.load()}
        >
          Refresh matches
        </button>
        <listing-search
          label="Search duplicate matches"
          .listing=${listing}
          .revision=${this.revision}
        ></listing-search>
        ${!state.items.length && !state.loading && !state.error ? html`<p class="field-help">${state.page > 1 ? 'No matches on this page. Choose Previous to review earlier matches.' : 'No matching duplicate profiles. Try another name or email.'}</p>` : nothing}
        ${state.items.map(
          (match) =>
            html`<article class="duplicate-row">
              <div class="duplicate-identities">
                ${[match.first, match.second].map(
                  (profile) =>
                    html`<div class="duplicate-person">
                      <lens-avatar .name=${profile.name}></lens-avatar>
                      <div>
                        <strong>${profile.name}</strong>
                        <div class="muted text-xs">
                          ${profile.providers.map(titleCase).join(', ') || 'No linked platforms'}
                        </div>
                      </div>
                    </div>`,
                )}
                <p class="field-help duplicate-email">Shared email: ${match.email}</p>
              </div>
              <div class="duplicate-actions">
                <button
                  class="button small"
                  ?disabled=${this.workspace.busy}
                  @click=${() => this.controller.review(match)}
                >
                  Review profiles
                </button>
                <button
                  class="button small"
                  ?disabled=${this.workspace.busy}
                  @click=${() => this.workspace.run(() => this.controller.keepSeparate(match), 'Profiles will stay separate.')}
                >
                  Keep separate
                </button>
              </div>
            </article>`,
        )}
        <listing-pagination
          label="Duplicate matches"
          .listing=${listing}
          .revision=${this.revision}
        ></listing-pagination>
      </div>
    </details>`;
  }
}
customElements.define('people-duplicates', PeopleDuplicates);
