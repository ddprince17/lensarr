import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { SynchronizationController } from '../controllers/synchronization-controller';
import { icon } from '../templates/icon';
import { syncOutcome, syncStage } from '../templates/sync-outcome';
import { dateTime, number, titleCase } from '../utils/formatting';
import './sync-technical-details';

export class SyncRunDetail extends ControllerView<SynchronizationController> {
  override firstUpdated(): void {
    this.scrollIntoView({ block: 'nearest' });
  }

  render() {
    const state = this.controller.state;
    const run = state.detail;
    return html`<section
      class="card mt-5"
      aria-label="Import details"
      aria-busy=${state.detailLoading}
    >
      <div class="card-header">
        <h2>${run ? `${run.connectionName} import` : 'Import details'}</h2>
        <button
          class="icon-button"
          aria-label="Close import details"
          @click=${() => this.controller.closeRun()}
        >
          ${icon('close')}
        </button>
      </div>
      <div class="sync-detail-body">
        ${state.detailLoading ? html`<p class="flex items-center gap-2" role="status"><span class="spinner sync-spinner"></span>Loading import details…</p>` : nothing}
        ${state.detailError ? html`<p class="error" role="alert">${state.detailError}</p>` : nothing}
        ${
          run
            ? html`
                <div class="flex flex-wrap items-center gap-3 mb-4">
                  ${syncOutcome(run.status)}<span class="muted text-xs"
                    >${syncStage(run.stage)}</span
                  >
                </div>
                <dl class="sync-facts">
                  <div>
                    <dt>Requested by</dt>
                    <dd>${run.requestedBy} · ${titleCase(run.trigger)}</dd>
                  </div>
                  <div>
                    <dt>Queued</dt>
                    <dd>${dateTime(run.queuedAt)}</dd>
                  </div>
                  <div>
                    <dt>Started</dt>
                    <dd>${dateTime(run.startedAt)}</dd>
                  </div>
                  <div>
                    <dt>Finished</dt>
                    <dd>${dateTime(run.finishedAt)}</dd>
                  </div>
                </dl>
                ${run.historyScope ? html`<p class="field-help mt-3">History requested: ${run.historyScope === 'all-retained' ? 'All retained Plex history' : `Updates since ${dateTime(run.historySince)} (two-day overlap)`}. Reporting-period filters affect dashboards only.</p>` : nothing}
                ${
                  run.error
                    ? html`<div class="error mt-4">
                          <strong>${run.error}</strong>
                          <ul class="sync-remediation">
                            ${run.remediation.map((tip) => html`<li>${tip}</li>`)}
                          </ul>
                        </div>
                        <sync-technical-details .run=${run}></sync-technical-details>`
                    : nothing
                }
                <h3 class="mt-5">Records processed</h3>
                <dl class="sync-facts mt-3">
                  ${[
                    ['Movies', run.counts.movies],
                    ['TV series', run.counts.series],
                    ['Episodes', run.counts.episodes],
                    ['New source items', run.counts.newItems],
                    ['Newly unavailable items', run.counts.unavailableItems],
                    ['People', run.counts.people],
                    ['New people', run.counts.newPeople],
                    ['Playback records', run.counts.playbackRecords],
                    ['Provider counters', run.counts.usageCounters],
                    ['Watch-time buckets', run.counts.watchTimeBuckets ?? 0],
                    ['Requests', run.counts.requests],
                    ['Community snapshots', run.counts.communitySnapshots],
                    ['Images downloaded', run.counts.imagesDownloaded ?? 0],
                    ['Images reused', run.counts.imagesReused ?? 0],
                    ['Image refresh failures', run.counts.imageFailures ?? 0],
                  ].map(
                    ([label, count]) =>
                      html`<div>
                        <dt>${label}</dt>
                        <dd>${number(count as number)}</dd>
                      </div>`,
                  )}
                </dl>
                <p class="field-help mt-3">
                  Processed records include updates to existing data. Playback records and provider
                  counters are reported separately; these counts do not add plays to your dashboard.
                </p>
                ${
                  run.status === 'succeeded' ||
                  run.counts.movies + run.counts.series + run.counts.people > 0
                    ? html` <div class="sync-previews mt-5">
                        <div>
                          <h3>Titles in this import</h3>
                          <p class="field-help">
                            Showing ${run.titles.length} of
                            ${number(run.counts.movies + run.counts.series)} movies and series.
                            Episodes are counted above.
                          </p>
                          ${
                            run.titles.length
                              ? html`<ul>
                                  ${run.titles.map((title) => html`<li><span>${title.title}</span><small class="muted">${title.kind === 'series' ? 'Series' : 'Movie'}${title.isNew ? ' · New' : ''}</small></li>`)}
                                </ul>`
                              : html`<p class="field-help">
                                  No movie or series metadata in this import.
                                </p>`
                          }
                        </div>
                        <div>
                          <h3>People in this import</h3>
                          <p class="field-help">
                            Showing ${run.people.length} of ${number(run.counts.people)} people
                            represented by provider accounts.
                          </p>
                          ${
                            run.people.length
                              ? html`<ul>
                                  ${run.people.map((person) => html`<li><span>${person.name}</span>${person.isNew ? html`<small class="muted">New</small>` : nothing}</li>`)}
                                </ul>`
                              : html`<p class="field-help">No people in this import.</p>`
                          }
                        </div>
                      </div>`
                    : nothing
                }
                ${
                  run.warnings.length
                    ? html`<div class="notice mt-5">
                        <h3>Coverage notes</h3>
                        <ul class="sync-remediation">
                          ${run.warnings.map((warning) => html`<li>${warning}</li>`)}
                        </ul>
                      </div>`
                    : nothing
                }
              `
            : nothing
        }
      </div>
    </section>`;
  }
}
customElements.define('sync-run-detail', SyncRunDetail);
