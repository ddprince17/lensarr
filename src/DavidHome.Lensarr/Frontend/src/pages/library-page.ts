import '../tv-browser.css';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import '../components/listing-pagination';
import { ControllerView } from '../components/controller-view';
import type { LibraryController } from '../controllers/library-controller';
import type { Media } from '../models/media';
import type { TvBrowseRow } from '../models/tv-browse-row';
import { listingEmpty } from '../templates/listing-empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { tvViewControl } from '../templates/tv-view-control';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import { date, number, size } from '../utils/formatting';

export class LibraryPage extends ControllerView<LibraryController> {
  private readonly expandedRoots = new Set<string>();
  private lastView = '';
  protected override updated(_changed: PropertyValues) {
    const state = this.controller.state;
    if (state.view !== this.lastView) {
      this.expandedRoots.clear();
      this.lastView = state.view;
    }
    const keys = new Set(this.controller.listing.state.items.map((item) => item.key));
    for (const key of this.expandedRoots) if (!keys.has(key)) this.expandedRoots.delete(key);
  }
  private async toggle(item: Media) {
    if (this.expandedRoots.delete(item.key)) {
      this.requestUpdate();
      return;
    }
    this.expandedRoots.add(item.key);
    this.requestUpdate();
    await import('../components/tv-hierarchy');
  }
  render() {
    const state = this.controller.state,
      flat = state.view !== 'grouped';
    const listing = flat ? this.controller.tvBrowse.listing : this.controller.listing;
    return html`${heading('Every title, in focus', 'Browse popularity, viewing history, and the space your media occupies.', periodPicker(this.workspace))}
      <section class="card" aria-busy=${listing.state.loading}>
        <div class="toolbar tv-results-toolbar">
          <div class="search-field">
            ${icon('search')}<input
              aria-label="Search library"
              placeholder=${flat ? `Search TV ${state.view}…` : 'Search your library…'}
              .value=${live(state.search)}
              @input=${(event: Event) => this.controller.searchLibrary((event.target as HTMLInputElement).value)}
            />
          </div>
          ${tvViewControl(
            state.view,
            (view) =>
              void this.workspace.run(async () => {
                await import('../components/tv-browse-list');
                await this.controller.setView(view);
              }),
            'Media library view',
          )}
          <select
            aria-label="Media type"
            .value=${live(state.kind)}
            @change=${(event: Event) => this.controller.filterLibrary('kind', (event.target as HTMLSelectElement).value)}
          >
            <option value="">All titles</option>
            <option value="movie">Movies</option>
            <option value="series">TV series</option>
          </select>
          <select
            aria-label="Sort library"
            .value=${live(flat ? this.controller.tvBrowse.state.sort : state.sort)}
            @change=${(event: Event) => this.controller.filterLibrary('sort', (event.target as HTMLSelectElement).value)}
          >
            ${
              flat
                ? html`<option value="title">Title A–Z</option>
                    <option value="recent">Latest activity (all time)</option>
                    <option value="most">Most plays (all time)</option>
                    <option value="least">Fewest plays (all time)</option>`
                : html`<option value="popular">Most popular</option>
                    <option value="least">Least popular</option>
                    <option value="lastPlayed">Oldest last played</option>
                    <option value="size">Largest size</option>
                    <option value="added">Recently added</option>
                    <option value="title">Title A–Z</option>`
            }</select
          ><span class="muted text-xs ml-auto">${listing.state.loading ? 'Updating…' : ''}</span>
        </div>
        ${
          flat
            ? html`<p class="tv-browse-caption">
                  TV ${state.view} only. Use Grouped for movies and series. ${this.workspace.period}
                  metrics.${this.controller.tvBrowse.state.sort !== 'title' ? ' Activity/play rankings use all recorded history.' : nothing}
                </p>
                <tv-browse-list
                  .workspace=${this.workspace}
                  .controller=${this.controller.tvBrowse}
                  .onDetails=${(row: TvBrowseRow) => void this.controller.media.showMedia(row.rootItem, row)}
                  .revision=${this.revision}
                ></tv-browse-list>`
            : this.controller.listing.state.items.length
              ? html`<div class="table-wrap">
                  <table class="library-table" aria-label="Media library">
                    <thead>
                      <tr>
                        <th>Title</th>
                        <th>Recorded plays</th>
                        <th>Watch hours</th>
                        <th>Viewers</th>
                        <th>Last played</th>
                        <th>Size</th>
                        <th></th>
                      </tr>
                    </thead>
                    <tbody>
                      ${this.controller.listing.state.items.map(
                        (item) =>
                          html`<tr>
                              <td>
                                <div class="media-group-title">
                                  ${item.kind === 'series' ? html`<button class="tv-disclosure" aria-label=${`${this.expandedRoots.has(item.key) ? 'Collapse' : 'Expand'} seasons in ${item.title}`} aria-expanded=${this.expandedRoots.has(item.key)} aria-controls=${`series-${item.key}`} @click=${() => void this.toggle(item)}><span aria-hidden="true">${this.expandedRoots.has(item.key) ? '−' : '+'}</span></button>` : html`<span class="tv-disclosure-space" aria-hidden="true"></span>`}
                                  <button
                                    class="title-cell text-left border-0 bg-transparent p-0"
                                    aria-label=${`View details for ${item.title}`}
                                    @click=${() => this.controller.media.showMedia(item)}
                                  >
                                    <lens-poster
                                      title=${item.title}
                                      .src=${item.posterUrl ?? ''}
                                      compact
                                    ></lens-poster>
                                    <div>
                                      <strong>${item.title}</strong
                                      ><small
                                        >${item.year ?? 'Unknown year'} /
                                        ${item.kind === 'movie' ? 'Movie' : 'TV series'}${item.protectedItem ? ' / Preserved' : ''}</small
                                      >
                                    </div>
                                  </button>
                                </div>
                              </td>
                              <td>
                                <strong class="font-medium">${number(item.recordedPlays)}</strong
                                >${item.nativeHistoryPlays ? html`<div class="muted text-xs mt-1">${item.plays} qualified / ${item.nativeHistoryPlays} native records</div>` : nothing}${item.providerPlayCount != null ? html`<div class="muted text-xs mt-1">${item.providerPlayCount} provider counter</div>` : nothing}
                              </td>
                              <td>
                                ${watchHours(item.watchHours, item.watchTime)}${watchTimeDetails(item.watchTime, true)}
                              </td>
                              <td>${number(item.uniqueViewers)}</td>
                              <td>${date(item.lastPlayedAt)}</td>
                              <td>${size(item.estimatedBytes)}</td>
                              <td>
                                ${this.workspace.admin ? html`<button class="icon-button" title="Preserve this title" aria-label=${`Preserve ${item.title}`} @click=${() => this.controller.preservation.preserveItem(item)}>${icon('shield')}</button>` : nothing}
                              </td>
                            </tr>
                            ${
                              this.expandedRoots.has(item.key)
                                ? html`<tr class="tv-detail-row">
                                    <td colspan="7">
                                      <div id=${`series-${item.key}`}>
                                        <tv-hierarchy
                                          .workspace=${this.workspace}
                                          .root=${item}
                                          .embedded=${true}
                                          .onDetails=${(row: TvBrowseRow) => void this.controller.media.showMedia(row.rootItem, row)}
                                          .revision=${this.revision}
                                        ></tv-hierarchy>
                                      </div>
                                    </td>
                                  </tr>`
                                : nothing
                            }`,
                      )}
                    </tbody>
                  </table>
                </div>`
              : listingEmpty(
                  this.controller.listing,
                  state.search ? 'No matching titles' : 'Your library is ready for a connection',
                  state.search
                    ? 'Try a different title or media type.'
                    : 'Add a media server in Settings and sync its catalog.',
                )
        }
        ${!flat ? html`<listing-pagination label="Titles" singularLabel="Title" .listing=${this.controller.listing} .revision=${this.revision}></listing-pagination>` : nothing}
      </section>
      <div class="help-note">
        ${icon('info')}First available means the earliest date reported by a source. First observed
        means when this app first saw it; neither relies on the file's last-modified timestamp.
      </div>`;
  }
}
customElements.define('library-page', LibraryPage);
