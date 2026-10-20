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
    return html`<div class="flex items-start gap-5">
        <div class="w-28 shrink-0">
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
                aria-busy=${this.controller.state.watchersLoading}
              >
                <h3>Who watched</h3>
                ${
                  this.controller.state.watchersLoading
                    ? html`<p class="field-help flex items-center gap-2" role="status">
                        <span class="spinner sync-spinner"></span>Loading viewer activity…
                      </p>`
                    : this.controller.state.watchersError
                      ? html`<div class="error" role="alert">
                            ${this.controller.state.watchersError}
                          </div>
                          <button
                            type="button"
                            class="button small"
                            @click=${() => {
                              void this.controller.retryWatchers();
                            }}
                          >
                            Retry viewer activity
                          </button>`
                      : this.controller.state.watchers.length
                        ? html`<div class="table-wrap">
                            <table>
                              <thead>
                                <tr>
                                  <th>Person</th>
                                  <th>Recorded plays</th>
                                  <th>Evidence</th>
                                  <th>Hours</th>
                                </tr>
                              </thead>
                              <tbody>
                                ${this.controller.state.watchers.map(
                                  (w) =>
                                    html`<tr>
                                      <td>${w.name}</td>
                                      <td>${number(w.recordedPlays)}</td>
                                      <td>
                                        ${w.plays} qualified · ${w.nativeHistoryPlays}
                                        native${w.providerPlayCount != null ? ` · ${w.providerPlayCount} counter` : ''}
                                      </td>
                                      <td>
                                        ${watchHours(w.watchHours, w.watchTime)}${watchTimeDetails(w.watchTime)}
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
              </section>
              <div class="report-section">
                <h3>Catalog sources</h3>
                ${m.sources.map(
                  (s) =>
                    html`<details class="text-xs mb-4">
                      <summary>
                        ${s.libraryName} · Item ${s.externalId} · Added ${date(s.sourceAddedAt)}
                      </summary>
                      <div class="muted mt-2 break-all">
                        ${Object.entries(s.providerIds).map(([k, v]) => html`<span class="tag mr-2">${k}: ${v}</span>`)}${s.files.map((f) => html`<p class="mt-2">${f.path} · ${size(f.sizeBytes)}</p>`)}
                      </div>
                    </details>`,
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
