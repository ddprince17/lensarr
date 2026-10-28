import { html, nothing } from 'lit';
import '../components/listing-pagination';
import { ControllerView } from '../components/controller-view';
import type { LibraryController } from '../controllers/library-controller';
import { listingEmpty } from '../templates/listing-empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

import { date, number, size } from '../utils/formatting';
export class LibraryPage extends ControllerView<LibraryController> {
  render() {
    return html`${heading('Every title, in focus', 'Browse popularity, viewing history, and the space your media occupies.', periodPicker(this.workspace))}
      <section class="card" aria-busy=${this.controller.listing.state.loading}>
        <div class="toolbar">
          <div class="search-field">
            ${icon('search')}<input
              aria-label="Search library"
              placeholder="Search your library…"
              .value=${this.controller.state.search}
              @input=${(e: Event) => this.controller.searchLibrary((e.target as HTMLInputElement).value)}
            />
          </div>
          <select
            aria-label="Media type"
            .value=${this.controller.state.kind}
            @change=${(e: Event) => this.controller.filterLibrary('kind', (e.target as HTMLSelectElement).value)}
          >
            <option value="">All titles</option>
            <option value="movie">Movies</option>
            <option value="series">TV series</option></select
          ><select
            aria-label="Sort library"
            .value=${this.controller.state.sort}
            @change=${(e: Event) => this.controller.filterLibrary('sort', (e.target as HTMLSelectElement).value)}
          >
            <option value="popular">Most popular</option>
            <option value="least">Least popular</option>
            <option value="lastPlayed">Oldest last played</option>
            <option value="size">Largest size</option>
            <option value="added">Recently added</option>
            <option value="title">Title A–Z</option></select
          ><span class="muted text-xs ml-auto"
            >${this.controller.listing.state.loading ? 'Updating…' : ''}</span
          >
        </div>
        ${
          this.controller.listing.state.items.length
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
                      (m) =>
                        html`<tr>
                          <td>
                            <button
                              class="title-cell text-left border-0 bg-transparent p-0"
                              @click=${() => this.controller.media.showMedia(m)}
                            >
                              <lens-poster
                                title=${m.title}
                                .src=${m.posterUrl ?? ''}
                                compact
                              ></lens-poster>
                              <div>
                                <strong>${m.title}</strong
                                ><small
                                  >${m.year ?? 'Unknown year'} ·
                                  ${m.kind === 'movie' ? 'Movie' : 'TV series'}
                                  ${m.protectedItem ? '· Preserved' : ''}</small
                                >
                              </div>
                            </button>
                          </td>
                          <td>
                            <strong class="font-medium">${number(m.recordedPlays)}</strong
                            >${m.nativeHistoryPlays ? html`<div class="muted text-xs mt-1">${m.plays} qualified · ${m.nativeHistoryPlays} native records</div>` : nothing}${m.providerPlayCount != null ? html`<div class="muted text-xs mt-1">${m.providerPlayCount} provider counter</div>` : nothing}
                          </td>
                          <td>
                            ${watchHours(m.watchHours, m.watchTime)}${watchTimeDetails(m.watchTime, true)}
                          </td>
                          <td>${number(m.uniqueViewers)}</td>
                          <td>${date(m.lastPlayedAt)}</td>
                          <td>${size(m.estimatedBytes)}</td>
                          <td>
                            ${this.workspace.admin ? html`<button class="icon-button" title="Preserve this title" aria-label=${`Preserve ${m.title}`} @click=${() => this.controller.preservation.preserveItem(m)}>${icon('shield')}</button>` : nothing}
                          </td>
                        </tr>`,
                    )}
                  </tbody>
                </table>
              </div>`
            : listingEmpty(
                this.controller.listing,
                this.controller.state.search
                  ? 'No matching titles'
                  : 'Your library is ready for a connection',
                this.controller.state.search
                  ? 'Try a different title or media type.'
                  : 'Add a media server in Settings and sync its catalog.',
              )
        }
        <listing-pagination
          label="Titles"
          .listing=${this.controller.listing}
          .revision=${this.revision}
        ></listing-pagination>
      </section>
      <div class="help-note">
        ${icon('info')}First available means the earliest date reported by a source. First observed
        means when this app first saw it; neither relies on the file's last-modified timestamp.
      </div>`;
  }
}
customElements.define('library-page', LibraryPage);
