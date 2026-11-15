import { html, nothing } from 'lit';
import '../components/listing-pagination';
import '../components/sync-connection-card';
import '../components/sync-run-detail';
import { ControllerView } from '../components/controller-view';
import type { SynchronizationController } from '../controllers/synchronization-controller';
import { listingEmpty } from '../templates/listing-empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { syncOutcome } from '../templates/sync-outcome';
import { dateTime, number, titleCase } from '../utils/formatting';

export class SynchronizationPage extends ControllerView<SynchronizationController> {
  render() {
    const state = this.controller.state;
    const data = state.overview;
    if (!data)
      return html`<listing-pagination
        label="Imports"
        .listing=${this.controller.listing}
        .revision=${this.revision}
      ></listing-pagination>`;
    return html`${heading(
        'Every import, accounted for',
        'Follow each connection from queued work to imported records, with a clear path when something needs attention.',
        html` <button
          class="button primary"
          ?disabled=${this.workspace.busy || data.running || data.queued || this.workspace.session?.demo}
          @click=${() => this.workspace.run(() => this.controller.queue())}
        >
          ${icon('refresh')}Sync all connections
        </button>`,
      )}
      <div class="sync-retention help-note">
        ${icon('clock')}Import history is kept for ${data.retentionDays} days. Title and people
        previews show up to 100 entries each.
      </div>
      ${
        data.connections.length
          ? html`<div class="sync-connections">
              ${data.connections.map((connection) => html`<sync-connection-card .controller=${this.controller} .revision=${this.revision} .connection=${connection}></sync-connection-card>`)}
            </div>`
          : html`<section class="card">
              ${listingEmpty(this.controller.listing, 'Start with a connection', 'Add Plex or Jellyfin in Settings. Import progress and results will appear here.', 'refresh')}
              <div class="flex justify-center pb-5">
                <a class="button" href="#settings">Open settings</a>
              </div>
            </section>`
      }
      ${state.detailId ? html`<sync-run-detail .controller=${this.controller} .revision=${this.revision}></sync-run-detail>` : nothing}
      <section
        class="card mt-5"
        aria-label="Import history"
        aria-busy=${this.controller.listing.state.loading}
      >
        <div class="card-header">
          <h2>Import history</h2>
          <button
            class="button small"
            ?disabled=${this.controller.listing.state.loading}
            @click=${() => this.workspace.run(() => this.controller.load())}
          >
            ${icon('refresh')}Refresh
          </button>
        </div>
        <div class="toolbar">
          <select
            aria-label="Filter sync connection"
            .value=${state.connectionId}
            @change=${(event: Event) => {
              state.connectionId = (event.target as HTMLSelectElement).value;
              void this.workspace.run(() => this.controller.load());
            }}
          >
            <option value="">All connections</option>
            ${data.connections.map((connection) => html`<option value=${connection.id}>${connection.name}</option>`)}
          </select>
          <select
            aria-label="Filter sync outcome"
            .value=${state.outcome}
            @change=${(event: Event) => {
              state.outcome = (event.target as HTMLSelectElement).value;
              void this.workspace.run(() => this.controller.load());
            }}
          >
            <option value="">All outcomes</option>
            ${['queued', 'running', 'succeeded', 'failed', 'interrupted', 'cancelled'].map((outcome) => html`<option value=${outcome}>${titleCase(outcome)}</option>`)}
          </select>
        </div>
        ${
          this.controller.listing.state.items.length
            ? html`<div class="table-wrap">
                <table class="sync-table" aria-label="Import history">
                  <thead>
                    <tr>
                      <th>Connection</th>
                      <th>Outcome</th>
                      <th>Started</th>
                      <th>Requested by</th>
                      <th>Processed</th>
                      <th></th>
                    </tr>
                  </thead>
                  <tbody>
                    ${this.controller.listing.state.items.map(
                      (run) =>
                        html`<tr>
                          <td>
                            <strong>${run.connectionName}</strong>
                            <div class="muted text-xs">${titleCase(run.kind)}</div>
                          </td>
                          <td>${syncOutcome(run.status)}</td>
                          <td>${dateTime(run.startedAt || run.queuedAt)}</td>
                          <td>
                            ${run.requestedBy}
                            <div class="muted text-xs">${titleCase(run.trigger)}</div>
                          </td>
                          <td>
                            ${run.status === 'succeeded' ? html`${number(run.counts.movies + run.counts.series)} titles · ${number(run.counts.people)} people` : '—'}
                          </td>
                          <td>
                            <button
                              class="button small"
                              aria-label=${`View import ${run.connectionName} ${dateTime(run.queuedAt)}`}
                              @click=${() => void this.controller.showRun(run.id)}
                            >
                              View details
                            </button>
                          </td>
                        </tr>`,
                    )}
                  </tbody>
                </table>
              </div>`
            : listingEmpty(
                this.controller.listing,
                'No matching imports',
                'Completed and failed imports will appear here within the retention period.',
                'refresh',
              )
        }
        <listing-pagination
          label="Imports"
          .listing=${this.controller.listing}
          .revision=${this.revision}
        ></listing-pagination>
      </section>`;
  }
}
customElements.define('synchronization-page', SynchronizationPage);
