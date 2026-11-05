import '../components/listing-pagination';
import '../components/media-source-files';
import '../components/media-requesters';
import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';
import type { MediaController } from '../controllers/media-controller';
import { icon } from '../templates/icon';

import { date, number, size } from '../utils/formatting';
export class MediaDetail extends ControllerView<MediaController> {
  override disconnectedCallback(): void {
    this.controller?.cancelWatchers();
    super.disconnectedCallback();
  }

  render() {
    const m = this.controller.state.detailMedia!;
    return html`<div class="media-detail-heading">
        <div>
          <lens-poster title=${m.title} .src=${m.posterUrl ?? ''}></lens-poster>
        </div>
        <div>
          <div class="eyebrow">
            ${m.kind === 'movie' ? 'Movie' : 'TV series'} · ${m.year ?? 'Year unknown'}
          </div>
          <h2 class="mb-3">${m.title}</h2>
          <div class="chips">
            ${m.genres.map((g) => html`<span class="tag">${g}</span>`)}${m.ratings.map((g) => html`<span class="tag">${g}</span>`)}
          </div>
          <div class="text-xs muted">
            ${number(m.recordedPlays)} recorded plays · ${watchHours(m.watchHours, m.watchTime)}
            watch hours · ${number(m.uniqueViewers)} viewers
          </div>
          ${watchTimeDetails(m.watchTime)}
          <div class="text-xs muted mt-2">
            ${number(m.plays)} qualified plays · ${number(m.nativeHistoryPlays)} native history
            records${m.providerPlayCount != null ? ` · ${m.providerPlayCount} provider counter` : ''}
          </div>
        </div>
      </div>
      ${m.kind === 'series' ? html`<tv-hierarchy .workspace=${this.workspace} .root=${m} .scope=${this.controller.state.detailScope} .revision=${this.revision}></tv-hierarchy>` : nothing}
      <div class="report-section">
        <div class="form-grid">
          <div class="field">
            <label>First available (source-reported)</label
            ><span class="text-xs">${date(m.firstAvailableAt)}</span>
          </div>
          <div class="field">
            <label>First observed by this app</label
            ><span class="text-xs">${date(m.firstObservedAt)}</span>
          </div>
          <div class="field">
            <label>Last recorded activity</label
            ><span class="text-xs">${date(m.lastPlayedAt)}</span>
          </div>
          <div class="field">
            <label>Estimated unique file size</label
            ><span class="text-xs">${size(m.estimatedBytes)}</span>
          </div>
        </div>
      </div>
      ${
        this.workspace.admin
          ? html`<section
                class="report-section"
                aria-label="Viewer activity"
                aria-busy=${this.controller.listing.state.loading}
              >
                <h3>Who watched</h3>
                ${
                  this.controller.listing.state.loading
                    ? html`<p class="field-help flex items-center gap-2" role="status">
                        <span class="spinner sync-spinner"></span>Loading viewer activity…
                      </p>`
                    : this.controller.listing.state.error
                      ? nothing
                      : this.controller.listing.state.items.length
                        ? html`<div class="table-wrap">
                            <table class="viewer-table" aria-label="Who watched">
                              <thead>
                                <tr>
                                  <th>Person</th>
                                  <th>Recorded plays</th>
                                  <th>Evidence</th>
                                  <th>Hours</th>
                                </tr>
                              </thead>
                              <tbody>
                                ${this.controller.listing.state.items.map(
                                  (w) =>
                                    html`<tr>
                                      <td>
                                        ${m.kind === 'series' ? html`<button class="button small" aria-label=${`View episodes watched by ${w.name}`} @click=${() => void this.querySelector<import('../components/tv-hierarchy').TvHierarchy>('tv-hierarchy')?.viewPerson(w.id, w.name)}>${w.name}</button>` : w.name}
                                      </td>
                                      <td>${number(w.recordedPlays)}</td>
                                      <td>
                                        ${w.plays} qualified · ${w.nativeHistoryPlays}
                                        native${w.providerPlayCount != null ? ` · ${w.providerPlayCount} counter` : ''}
                                      </td>
                                      <td>
                                        ${watchHours(w.watchHours, w.watchTime)}${watchTimeDetails(w.watchTime, true)}
                                      </td>
                                    </tr>`,
                                )}
                              </tbody>
                            </table>
                          </div>`
                        : html`<div class="field-help">
                            No linked viewer activity in this reporting period.
                          </div>`
                }
                <listing-pagination
                  label="Viewers"
                  .listing=${this.controller.listing}
                  .revision=${this.revision}
                ></listing-pagination>
              </section>
              <media-requesters .titleKey=${m.key}></media-requesters>
              <div class="report-section">
                <h3>Catalog sources</h3>
                ${m.sources.map(
                  (s) =>
                    html`<media-source-files
                      .workspace=${this.workspace}
                      .titleKey=${m.key}
                      .source=${s}
                    ></media-source-files>`,
                )}
                <div class="field-help">
                  ${m.sharedAssetsVerified ? 'Physical file identities are verified under the configured mappings.' : 'Shared file identity needs review before cleanup.'}
                </div>
                <button
                  class="button mt-4"
                  @click=${() => this.controller.preservation.preserveItem(m)}
                >
                  ${icon('shield')}Preserve this title
                </button>
              </div>`
          : nothing
      }`;
  }
}
customElements.define('media-detail', MediaDetail);
