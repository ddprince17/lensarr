import { html, nothing } from 'lit';
import type { PeopleDuplicatesController } from '../controllers/people-duplicates-controller';
import { icon } from '../templates/icon';
import { personDuplicateReason } from '../templates/person-duplicate-reason';
import { titleCase } from '../utils/formatting';
import { ControllerView } from './controller-view';
import './listing-pagination';
import './listing-search';

export class PeopleDuplicates extends ControllerView<PeopleDuplicatesController> {
  override disconnectedCallback(): void {
    super.disconnectedCallback();
    void this.controller.setOpen(false);
  }

  render() {
    const listing = this.controller.listing;
    const state = listing.state;
    return html`<details
      class="card people-duplicates"
      ?open=${this.controller.state.open}
      @toggle=${(event: Event) => void this.controller.setOpen((event.currentTarget as HTMLDetailsElement).open)}
    >
      <summary>
        <span>
          <strong
            >${state.error ? 'Duplicate check unavailable' : state.loading ? 'Checking for duplicate profiles' : 'Possible duplicate profiles'}</strong
          >
          <span class="muted"
            >${state.error ? 'Open this section to retry the check.' : state.loading ? 'Comparing profile and linked-account emails and usernames. Close this section to cancel.' : !this.controller.state.checked ? 'Open Review matches to compare profile and linked-account emails and usernames.' : 'Matching emails or usernames may belong to the same person. You decide which profiles to combine.'}</span
          >
        </span>
        <span class="duplicate-summary-action">Review matches${icon('chevron')}</span>
      </summary>
      <div class="duplicate-results" aria-busy=${state.loading}>
        <p class="field-help duplicate-guidance">
          Dismiss a suggestion to keep both profiles separate and hide this pair from future
          suggestions.
        </p>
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
        ${!state.items.length && !state.loading && !state.error && this.controller.state.checked ? html`<p class="field-help">${state.page > 1 ? 'No matches on this page. Choose Previous to review earlier matches.' : 'No matching duplicate profiles. Try another name or email.'}</p>` : nothing}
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
                <p class="duplicate-reason">${personDuplicateReason(match)}</p>
              </div>
              <div class="duplicate-actions">
                <button
                  class="button small primary"
                  ?disabled=${this.workspace.busy}
                  @click=${() => this.controller.review(match)}
                >
                  Review profiles
                </button>
                <button
                  class="button small"
                  ?disabled=${this.workspace.busy}
                  @click=${() => this.workspace.run(() => this.controller.keepSeparate(match), 'Suggestion dismissed. Profiles will stay separate.')}
                >
                  Dismiss suggestion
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
