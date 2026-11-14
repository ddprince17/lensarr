import '../tv-browser.css';
import '../components/listing-pagination';
import '../components/media-scope-files';
import '../components/media-requesters';
import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import type { MediaController } from '../controllers/media-controller';
import { date, number, size } from '../utils/formatting';
import { mediaArtworkSources } from '../utils/media-artwork';

/** Lists own navigation. This dialog contains exactly one scope's overview and lazy evidence. */
export class MediaDetail extends ControllerView<MediaController> {
  private identity = '';
  private readonly sections = new Set<string>();
  private historyLoaded = false;
  override disconnectedCallback(): void {
    this.controller?.cancelWatchers();
    super.disconnectedCallback();
  }
  private async openSection(name: string, event: Event) {
    if (!(event.target as HTMLElement).isConnected) return;
    const opened = (event.target as HTMLDetailsElement).open;
    if (!opened) this.sections.delete(name);
    else this.sections.add(name);
    if (opened && name === 'viewers') void this.controller.retryWatchers();
    if (opened && name === 'history') {
      await import('../components/tv-playback-history');
      this.historyLoaded = true;
    }
    this.requestUpdate();
  }
  private async personHistory(id: string, name: string) {
    this.sections.add('history');
    await import('../components/tv-playback-history');
    this.historyLoaded = true;
    this.requestUpdate();
    await this.updateComplete;
    this.querySelector<import('../components/tv-playback-history').TvPlaybackHistory>(
      'tv-playback-history',
    )?.selectViewer(id, name);
    this.querySelector<HTMLElement>('[data-evidence="history"] > summary')?.focus();
  }
  render() {
    const state = this.controller.state,
      scope = state.detailScope;
    if (!scope) return nothing;
    const identity = scope.rootKey + ':' + scope.key;
    if (identity !== this.identity) {
      this.identity = identity;
      this.sections.clear();
    }
    const overview = state.overview,
      item = overview?.item;
    return html`<article class="media-scope-overview" aria-busy=${state.overviewLoading}>
      <nav class="scope-breadcrumbs" aria-label="Media parents">
        ${overview?.parents.map(
          (parent) =>
            html`<button
              class="button small"
              @click=${async () => {
                await this.controller.showScope(parent);
                await this.updateComplete;
                this.querySelector<HTMLElement>('.media-scope-overview h2')?.focus();
              }}
            >
              ${parent.title}
            </button>`,
        )}
      </nav>
      <div class="media-detail-heading">
        <lens-poster
          title=${scope.title}
          .sources=${mediaArtworkSources(state.detailArtwork ?? undefined)}
          placeholder="none"
          ?landscape=${scope.kind === 'episode'}
        ></lens-poster>
        <div>
          <p class="scope-kind">
            ${scope.kind === 'movie' ? 'Movie overview' : scope.kind === 'series' ? 'Complete series overview' : scope.kind === 'season' ? 'Season overview' : 'Episode overview'}
          </p>
          <h2 tabindex="-1">${scope.title}</h2>
          ${
            item
              ? html`<div class="chips">
                    ${item.genres.map((text) => html`<span class="tag">${text}</span>`)}${item.ratings.map((text) => html`<span class="tag">${text}</span>`)}
                  </div>
                  <p>
                    ${number(item.recordedPlays)} recorded
                    ${item.recordedPlays === 1 ? 'play' : 'plays'} /
                    ${watchHours(item.watchHours, item.watchTime)} watch
                    ${item.watchHours === 1 ? 'hour' : 'hours'} / ${number(item.uniqueViewers)}
                    ${item.uniqueViewers === 1 ? 'viewer' : 'viewers'}
                  </p>
                  ${watchTimeDetails(item.watchTime)}
                  <p class="text-xs">
                    ${number(item.plays)} qualified ${item.plays === 1 ? 'play' : 'plays'} /
                    ${number(item.nativeHistoryPlays)} native history
                    ${item.nativeHistoryPlays === 1 ? 'record' : 'records'}${item.providerPlayCount != null ? ` / ${item.providerPlayCount} provider counter` : ''}
                  </p>`
              : nothing
          }
        </div>
      </div>
      ${state.overviewLoading ? html`<p role="status">Loading this ${scope.kind} overview…</p>` : nothing}
      ${
        state.overviewError
          ? html`<div role="alert">
              <p>${state.overviewError}</p>
              <button class="button" @click=${() => void this.controller.retryOverview()}>
                Retry overview
              </button>
            </div>`
          : nothing
      }
      ${
        item && overview
          ? html`<div class="report-section form-grid">
                <div class="field">
                  <label>First available (source-reported)</label
                  ><span>${date(item.firstAvailableAt)}</span>
                </div>
                <div class="field">
                  <label>First observed by this app</label
                  ><span>${date(item.firstObservedAt)}</span>
                </div>
                <div class="field">
                  <label>Last recorded activity</label><span>${date(item.lastPlayedAt)}</span>
                </div>
                <div class="field">
                  <label>Estimated unique file size</label><span>${size(item.estimatedBytes)}</span>
                </div>
              </div>
              ${
                this.workspace.admin && overview.capabilities.viewers
                  ? html`<details
                      class="scope-evidence"
                      data-evidence="viewers"
                      .open=${this.sections.has('viewers')}
                      @toggle=${(e: Event) => void this.openSection('viewers', e)}
                    >
                      <summary>Who watched</summary>
                      ${
                        this.sections.has('viewers')
                          ? html`<section
                              aria-label="Viewer activity"
                              aria-busy=${this.controller.listing.state.loading}
                            >
                              ${this.controller.listing.state.loading ? html`<p role="status">Loading viewer activity…</p>` : nothing}
                              ${
                                state.watchers.length
                                  ? html`<div class="table-wrap">
                                      <table
                                        class="viewer-table scope-viewers"
                                        aria-label="Who watched"
                                      >
                                        <thead>
                                          <tr>
                                            <th>Person</th>
                                            <th>Recorded plays</th>
                                            <th>Evidence</th>
                                            <th>Hours</th>
                                          </tr>
                                        </thead>
                                        <tbody>
                                          ${state.watchers.map(
                                            (w) =>
                                              html`<tr>
                                                <td>
                                                  ${overview.capabilities.history ? html`<button class="button small" aria-label=${`View episodes watched by ${w.name}`} @click=${() => void this.personHistory(w.id, w.name)}>${w.name}</button>` : w.name}
                                                </td>
                                                <td>${number(w.recordedPlays)}</td>
                                                <td>
                                                  ${number(w.plays)} qualified /
                                                  ${number(w.nativeHistoryPlays)}
                                                  native${w.providerPlayCount != null ? ` / ${w.providerPlayCount} counter` : ''}
                                                </td>
                                                <td>
                                                  ${watchHours(w.watchHours, w.watchTime)}${watchTimeDetails(w.watchTime, true)}
                                                </td>
                                              </tr>`,
                                          )}
                                        </tbody>
                                      </table>
                                    </div>`
                                  : nothing
                              }
                              ${!this.controller.listing.state.loading && !this.controller.listing.state.error && !state.watchers.length ? html`<p>No linked viewer activity in this reporting period.</p>` : nothing}
                              <listing-pagination
                                label="Viewers"
                                .listing=${this.controller.listing}
                                .revision=${this.revision}
                              ></listing-pagination>
                            </section>`
                          : nothing
                      }
                    </details>`
                  : nothing
              }
              ${
                overview.capabilities.history
                  ? html`<details
                      class="scope-evidence"
                      data-evidence="history"
                      .open=${this.sections.has('history')}
                      @toggle=${(e: Event) => void this.openSection('history', e)}
                    >
                      <summary>Viewing history</summary>
                      ${this.sections.has('history') && this.historyLoaded ? html`<tv-playback-history .workspace=${this.workspace} .root=${state.detailRoot} .scope=${scope.kind === 'series' || scope.kind === 'movie' ? undefined : scope} .revision=${this.revision}></tv-playback-history>` : nothing}
                    </details>`
                  : nothing
              }
              ${
                this.workspace.admin && overview.capabilities.files
                  ? html`<details
                      class="scope-evidence"
                      data-evidence="files"
                      .open=${this.sections.has('files')}
                      @toggle=${(e: Event) => void this.openSection('files', e)}
                    >
                      <summary>Files</summary>
                      ${this.sections.has('files') ? html`<media-scope-files .scope=${scope}></media-scope-files>` : nothing}
                    </details>`
                  : nothing
              }
              ${
                this.workspace.admin && overview.capabilities.relatedRequests
                  ? html`<details
                      class="scope-evidence"
                      data-evidence="requests"
                      .open=${this.sections.has('requests')}
                      @toggle=${(e: Event) => void this.openSection('requests', e)}
                    >
                      <summary>
                        ${scope.kind === 'episode' ? 'Related requests' : 'Retained requests'}
                      </summary>
                      ${this.sections.has('requests') ? html`<media-requesters .titleKey=${scope.rootKey} .scope=${scope}></media-requesters>` : nothing}
                    </details>`
                  : nothing
              }
              ${this.workspace.admin && overview.capabilities.preserve && (scope.kind === 'movie' || scope.kind === 'series') ? html`<div class="report-section"><button class="button" @click=${() => this.controller.preservation.preserveItem(item)}>Preserve this title</button></div>` : nothing}`
          : nothing
      }
    </article>`;
  }
}
customElements.define('media-detail', MediaDetail);
