import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { SynchronizationController } from '../controllers/synchronization-controller';
import type { SyncConnection } from '../models/sync-connection';
import { badge } from '../templates/badge';
import { icon } from '../templates/icon';
import { syncOutcome, syncStage } from '../templates/sync-outcome';
import { syncProgress } from '../templates/sync-progress';
import { dateTime, number, titleCase } from '../utils/formatting';

export class SyncConnectionCard extends ControllerView<SynchronizationController> {
  static properties = { ...ControllerView.properties, connection: { attribute: false } };
  connection!: SyncConnection;

  render() {
    const connection = this.connection;
    const run = connection.lastRun;
    const overview = this.controller.state.overview!;
    const queued =
      connection.enabled &&
      (overview.allConnectionsQueued || overview.queuedConnectionIds.includes(connection.id));
    return html`<section class="card sync-connection">
      <div class="flex items-center gap-3">
        <span class="provider-icon provider-${connection.kind}"
          >${connection.kind[0].toUpperCase()}</span
        >
        <div class="flex-1 min-w-0">
          <h3>${connection.name}</h3>
          <div class="muted text-xs">${titleCase(connection.kind)}</div>
        </div>
        ${!connection.enabled ? badge('disabled') : run?.status === 'running' ? syncOutcome('running') : queued ? syncOutcome('queued') : run ? syncOutcome(run.status) : connection.lastSuccessfulSync ? badge('active') : html`<span class="tag">No imports</span>`}
      </div>
      <p class="field-help mt-3">
        Last successful import<br /><strong>${dateTime(connection.lastSuccessfulSync)}</strong>
      </p>
      ${overview.running && overview.activeConnectionId === connection.id && overview.progress ? html`<p class="field-help" role="status">${syncProgress(overview.progress)}</p>` : run?.status === 'running' ? html`<p class="field-help" role="status">${syncStage(run.stage)}</p>` : nothing}
      ${run?.status === 'succeeded' ? html`<p class="field-help">${number(run.counts.movies + run.counts.series)} titles · ${number(run.counts.episodes)} episodes · ${number(run.counts.people)} people<br />${number(run.counts.playbackRecords)} playback records · ${number(run.counts.watchTimeBuckets ?? 0)} watch-time buckets processed</p>` : nothing}
      ${run?.error || connection.error ? html`<p class="error mt-3 mb-0">${run?.error || connection.error}</p>` : nothing}
      ${run?.remediation[0] ? html`<p class="field-help">${run.remediation[0]}</p>` : nothing}
      <div class="flex flex-wrap gap-2 mt-4">
        <button
          class="button small"
          aria-label=${`Sync ${connection.name}`}
          ?disabled=${!connection.enabled || overview.running || overview.queued || this.workspace.busy || this.workspace.session?.demo}
          @click=${() => this.workspace.run(() => this.controller.queue(connection.id))}
        >
          ${icon('refresh')}Sync connection
        </button>
        ${
          connection.kind === 'plex'
            ? html`<button
                class="button small"
                aria-label=${`Rescan all history for ${connection.name}`}
                title="Re-read every history page retained by Plex, without duplicating stored watches."
                ?disabled=${!connection.enabled || overview.running || overview.queued || this.workspace.busy || this.workspace.session?.demo}
                @click=${() => this.workspace.run(() => this.controller.queue(connection.id, true))}
              >
                Rescan all history
              </button>`
            : nothing
        }
        ${
          run
            ? html`<button
                class="button small"
                aria-label=${`View latest import for ${connection.name}`}
                @click=${() => {
                  void this.controller.showRun(run.id);
                }}
              >
                View latest import
              </button>`
            : nothing
        }
      </div>
    </section>`;
  }
}
customElements.define('sync-connection-card', SyncConnectionCard);
