import '../tv-browser.css';
import '../components/tv-browse-list';
import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { ControllerView } from '../components/controller-view';
import type { LibraryController } from '../controllers/library-controller';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { tvViewControl } from '../templates/tv-view-control';
import { number } from '../utils/formatting';
export class LibraryPage extends ControllerView<LibraryController> {
  render() {
    const state = this.controller.state,
      browse = this.controller.tvBrowse,
      flat = state.view !== 'grouped';
    const resultStatus =
      !browse || browse.listing.state.loading
        ? state.search.trim()
          ? 'Searching…'
          : 'Results updating…'
        : browse.listing.state.error
          ? 'Results unavailable.'
          : `${number(browse.state.totalCount)} ${browse.state.totalCount === 1 ? 'match' : 'matches'}${flat ? ` / TV ${state.view}` : ''}.`;
    return html`${heading('Every title, in focus', 'Browse popularity, viewing history, and the space your media occupies.', periodPicker(this.workspace))}
      <section
        class="card"
        aria-label="Media library"
        aria-busy=${browse?.listing.state.loading ?? true}
      >
        <div class="toolbar tv-results-toolbar">
          <div class="tv-filter-control tv-search-control">
            <label for="library-search">Search</label>
            <div class="search-field">
              ${icon('search')}<input
                id="library-search"
                type="search"
                aria-label="Search library"
                placeholder="Series, season, episode or movie…"
                .value=${live(state.search)}
                @input=${(e: Event) => this.controller.searchLibrary((e.target as HTMLInputElement).value)}
              />
            </div>
          </div>
          ${tvViewControl(state.view, (view) => void this.controller.setView(view), 'Media library view')}
          <label class="tv-filter-control tv-type-control"
            ><span>Type</span
            ><select
              aria-label="Media type"
              .value=${live(state.kind)}
              @change=${(e: Event) => this.controller.filterLibrary('kind', (e.target as HTMLSelectElement).value)}
            >
              <option value="">All titles</option>
              <option value="movie">Movies</option>
              <option value="series">TV series</option>
            </select></label
          >
          <label class="tv-filter-control tv-sort-control"
            ><span>Sort</span
            ><select
              aria-label="Sort library"
              .value=${live(browse?.state.sort ?? 'title')}
              @change=${(e: Event) => this.controller.filterLibrary('sort', (e.target as HTMLSelectElement).value)}
            >
              <option value="title">Title A–Z</option>
              <option value="recent">Latest activity (all time)</option>
              <option value="most">Most plays (all time)</option>
              <option value="least">Fewest plays (all time)</option>
            </select></label
          >
        </div>
        <p class="tv-browse-caption">
          ${resultStatus} Recorded plays:
          ${this.workspace.days ? `last ${this.workspace.days} days` : 'all recorded history'}.${browse && browse.state.sort !== 'title' ? ' Activity/play rankings use all recorded history.' : nothing}
          ${state.search ? html`<button class="button small" @click=${() => this.controller.searchLibrary('')}>Clear search</button>` : nothing}
        </p>
        ${browse ? html`<tv-browse-list .workspace=${this.workspace} .controller=${browse} .grouped=${!flat} .onDetails=${(row: MediaDiscoveryHit) => void this.controller.media.showMedia(row.root, row)} .revision=${this.revision}></tv-browse-list>` : html`<p class="tv-loading" role="status">Loading titles…</p>`}
      </section>`;
  }
}
customElements.define('library-page', LibraryPage);
