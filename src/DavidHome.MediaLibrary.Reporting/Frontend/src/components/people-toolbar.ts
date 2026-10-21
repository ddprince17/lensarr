import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { icon } from '../templates/icon';
import { number, titleCase } from '../utils/formatting';

export class PeopleToolbar extends ControllerView<PeopleController> {
  render() {
    const s = this.controller.state;
    return html`<section class="card people-controls" aria-label="Find people">
      <div class="toolbar">
        <div class="search-field">
          ${icon('search')}
          <input
            type="search"
            aria-label="Search people"
            placeholder="Search names, emails or accounts…"
            .value=${s.search}
            @input=${(e: Event) => this.controller.searchPeople((e.target as HTMLInputElement).value)}
          />
        </div>
        <select
          aria-label="Filter people by platform"
          .value=${s.platform}
          @change=${(e: Event) => this.controller.filterPeople('platform', (e.target as HTMLSelectElement).value)}
        >
          <option value="">All platforms</option>
          ${s.platforms.map((platform) => html`<option value=${platform}>${titleCase(platform)}</option>`)}
        </select>
        <select
          aria-label="Filter people by activity"
          .value=${s.activity}
          @change=${(e: Event) => this.controller.filterPeople('activity', (e.target as HTMLSelectElement).value)}
        >
          <option value="all">All activity</option>
          <option value="active">With activity</option>
          <option value="inactive">Without activity</option>
        </select>
        <select
          aria-label="Sort people"
          .value=${s.sort}
          @change=${(e: Event) => this.controller.filterPeople('sort', (e.target as HTMLSelectElement).value)}
        >
          <option value="hours">Most watch hours</option>
          <option value="plays">Most recorded plays</option>
          <option value="recent">Recently active</option>
          <option value="name">Name A–Z</option>
        </select>
        <span class="muted text-xs people-result-count" role="status"
          >${s.loading ? 'Updating…' : `${number(s.total)} ${s.total === 1 ? 'person' : 'people'}`}</span
        >
      </div>
      ${
        s.search || s.platform || s.activity !== 'all'
          ? html`<div class="people-filter-note">
              <span class="muted text-xs"
                >${s.platform ? `People linked to ${titleCase(s.platform)}. Figures include all their linked platforms.` : 'Filters apply to the complete people directory.'}</span
              >
              <button class="button small" @click=${() => this.controller.clearFilters()}>
                Clear filters
              </button>
            </div>`
          : nothing
      }
    </section>`;
  }
}
customElements.define('people-toolbar', PeopleToolbar);
