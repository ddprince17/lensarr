import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { LibraryController } from '../controllers/library-controller';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

import { date, number, size } from '../utils/formatting';
export class LibraryPage extends ControllerView<LibraryController> {
  render() {
    return html`${heading('Every title, in focus', 'Browse popularity, viewing history, and the space your media occupies.', periodPicker(this.workspace))}
      <section class="card">
        <div class="toolbar">
          <div class="search-field">
            ${icon('search')}<input
              aria-label="Search library"
              placeholder="Search your library…"
              .value=${this.controller.state.search}
              @input=${(e: Event) => {
                this.controller.state.search = (e.target as HTMLInputElement).value;
                this.controller.state.libraryPage = 1;
                clearTimeout(this.controller.searchTimer);
                this.controller.searchTimer = window.setTimeout(() => {
                  void this.workspace.run(() => this.controller.loadLibrary());
                }, 300);
              }}
            />
          </div>
          <select
            aria-label="Media type"
            .value=${this.controller.state.kind}
            @change=${(e: Event) => {
              this.controller.state.kind = (e.target as HTMLSelectElement).value;
              this.controller.state.libraryPage = 1;
              void this.workspace.run(() => this.controller.loadLibrary());
            }}
          >
            <option value="">All titles</option>
            <option value="movie">Movies</option>
            <option value="series">TV series</option></select
          ><select
            aria-label="Sort library"
            .value=${this.controller.state.sort}
            @change=${(e: Event) => {
              this.controller.state.sort = (e.target as HTMLSelectElement).value;
              this.controller.state.libraryPage = 1;
              void this.workspace.run(() => this.controller.loadLibrary());
            }}
          >
            <option value="popular">Most popular</option>
            <option value="least">Least popular</option>
            <option value="lastPlayed">Oldest last played</option>
            <option value="size">Largest size</option>
            <option value="added">Recently added</option>
            <option value="title">Title A–Z</option></select
          ><span class="muted text-xs ml-auto"
            >${number(this.controller.state.libraryTotal)} titles</span
          >
        </div>
        ${
          this.controller.state.library.length
            ? html`<div class="table-wrap">
                <table>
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
                    ${this.controller.state.library.map(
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
                            ${watchHours(m.watchHours, m.watchTime)}${watchTimeDetails(m.watchTime)}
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
            : empty(
                this.controller.state.search
                  ? 'No matching titles'
                  : 'Your library is ready for a connection',
                this.controller.state.search
                  ? 'Try a different title or media type.'
                  : 'Add a media server in Settings and sync its catalog.',
              )
        }
        <div class="table-footer">
          <span
            >${this.controller.state.libraryTotal ? `${(this.controller.state.libraryPage - 1) * 25 + 1}–${Math.min(this.controller.state.libraryPage * 25, this.controller.state.libraryTotal)} of ${number(this.controller.state.libraryTotal)}` : 'No titles'}</span
          >
          <div class="flex gap-2">
            <button
              class="button small"
              ?disabled=${this.controller.state.libraryPage <= 1 || this.workspace.busy}
              @click=${() => {
                this.controller.state.libraryPage--;
                void this.workspace.run(() => this.controller.loadLibrary());
              }}
            >
              Previous</button
            ><button
              class="button small"
              ?disabled=${this.controller.state.libraryPage * 25 >= this.controller.state.libraryTotal || this.workspace.busy}
              @click=${() => {
                this.controller.state.libraryPage++;
                void this.workspace.run(() => this.controller.loadLibrary());
              }}
            >
              Next
            </button>
          </div>
        </div>
      </section>
      <div class="help-note">
        ${icon('info')}First available means the earliest date reported by a source. First observed
        means when this app first saw it; neither relies on the file's last-modified timestamp.
      </div>`;
  }
}
customElements.define('library-page', LibraryPage);
