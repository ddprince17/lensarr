import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { periodPicker } from '../templates/period-picker';
import '../components/listing-pagination';
import '../components/people-toolbar';
import '../components/person-card';
import '../components/people-duplicates';

export class PeoplePage extends ControllerView<PeopleController> {
  render() {
    const s = this.controller.state;
    const listing = this.controller.listing.state;
    return html`${heading(this.workspace.admin ? 'The people behind the plays' : 'Your viewing story', 'Watch time, favourite titles, and activity across linked platforms.', periodPicker(this.workspace))}
      ${this.workspace.admin ? html`<people-duplicates .controller=${this.controller.duplicates} .revision=${this.revision}></people-duplicates>` : ''}
      <people-toolbar .controller=${this.controller} .revision=${this.revision}></people-toolbar>
      ${
        this.workspace.admin
          ? html`<div class="person-selection-actions">
              <label class="person-selection-control"
                ><input
                  type="checkbox"
                  aria-label="Select people on this page"
                  .checked=${listing.items.length > 0 && listing.items.every((p) => this.controller.selected.has(p.id))}
                  .indeterminate=${listing.items.some((p) => this.controller.selected.has(p.id)) && !listing.items.every((p) => this.controller.selected.has(p.id))}
                  @change=${(e: Event) => this.controller.selectPage((e.target as HTMLInputElement).checked)}
                />
                Select people on this page</label
              >
              <div
                class="person-selection-extra"
                ?inert=${!this.controller.selected.size}
                aria-hidden=${!this.controller.selected.size}
              >
                <span class="person-selection-count"
                  >${this.controller.selected.size || 24} selected
                  (${this.controller.selected.size ? this.controller.selected.size - listing.items.filter((p) => this.controller.selected.has(p.id)).length : 0}
                  not on this page)</span
                >
                <button class="button small" @click=${() => void this.controller.openBulk()}>
                  Edit selected
                </button>
                <button class="button small" @click=${() => this.controller.clearSelection()}>
                  Clear
                </button>
              </div>
            </div>`
          : ''
      }
      <section class="people-results" aria-label="People" aria-busy=${listing.loading}>
        ${
          listing.loading
            ? html`<div class="people-loading" role="status">
                <span class="spinner sync-spinner"></span>Loading people…
              </div>`
            : listing.items.length
              ? html`<div class="people-grid">
                  ${listing.items.map((person) => html`<person-card .person=${person} .controller=${this.controller} .revision=${this.revision}></person-card>`)}
                </div>`
              : html`<div class="card">
                  ${empty(s.search || s.platform || s.activity !== 'all' ? 'No matching people' : 'No linked people yet', s.search || s.platform || s.activity !== 'all' ? 'Try another name, platform or activity filter.' : this.workspace.admin ? 'Import your media-server users, then review links between their platform accounts.' : 'Ask an administrator to link your platform profile.', 'people')}
                </div>`
        }
      </section>
      <listing-pagination
        label="People"
        .listing=${this.controller.listing}
        .revision=${this.revision}
      ></listing-pagination>
      <p class="field-help">
        Each profile combines linked accounts using the selected period. Estimated hours are marked
        ≈. View activity for recent watches and the watch-time breakdown by connection.
      </p>`;
  }
}
customElements.define('people-page', PeoplePage);
