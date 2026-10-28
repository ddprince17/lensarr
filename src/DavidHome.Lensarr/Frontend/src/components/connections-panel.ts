import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import type { Connection } from '../models/connection';
import type { SyncRun } from '../models/sync-run';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { icon } from '../templates/icon';
import { syncOutcome, syncStage } from '../templates/sync-outcome';

import { date } from '../utils/formatting';
export class ConnectionsPanel extends ControllerView<SettingsController> {
  render() {
    const overview = this.controller.state.syncOverview;
    const syncBusy = !!(
      overview?.running ||
      overview?.queued ||
      this.workspace.status?.syncRunning ||
      this.workspace.status?.syncQueued
    );
    const syncDisabled = this.workspace.busy || this.workspace.session!.demo || syncBusy;
    return html`<section class="card connections-panel">
        <div class="card-header">
          <div>
            <h2>Platform connections</h2>
            <div class="subtitle mt-1">
              Save a connection, then sync its data. A successful import makes it Active.
            </div>
          </div>
          <button
            class="button primary"
            ?disabled=${this.workspace.session!.demo}
            @click=${() => this.controller.newConnection()}
          >
            ${icon('plus')}Add connection
          </button>
        </div>
        ${
          this.controller.state.connections.length
            ? this.controller.state.connections.map((connection) =>
                this.connectionCard(connection, syncDisabled),
              )
            : empty(
                'Connect your first platform',
                'Start with Plex or Jellyfin. Add the other platforms for viewing history, requests or download management.',
                'settings',
              )
        }
      </section>
      ${
        this.controller.state.connections.length
          ? html`<div class="mt-4">
              <button
                class="button"
                ?disabled=${syncDisabled || !this.controller.state.connections.some((connection) => connection.enabled)}
                @click=${() =>
                  this.workspace.run(
                    () => this.controller.syncLibrary(),
                    'Import queued. View progress and results in Sync status.',
                  )}
              >
                ${icon('refresh')}Sync all enabled connections
              </button>
              <p class="field-help mt-2">
                Enabled connections also import automatically at the interval set in Reporting &
                email.
              </p>
            </div>`
          : nothing
      }`;
  }

  private connectionCard(connection: Connection, syncDisabled: boolean) {
    const overview = this.controller.state.syncOverview;
    const run = overview?.connections.find((item) => item.id === connection.id)?.lastRun;
    const running = connection.enabled && run?.status === 'running';
    const queued =
      connection.enabled &&
      !!(overview?.allConnectionsQueued || overview?.queuedConnectionIds.includes(connection.id));
    const peers = this.controller.mediaPeers(connection);
    return html`<div class="connection-card">
      <div class="connection-summary">
        <span class="provider-icon provider-${connection.kind}"
          >${connection.kind[0].toUpperCase()}</span
        >
        <div class="connection-details">
          <h3 class="mb-1">${connection.name}</h3>
          <div class="muted text-xs">
            ${connection.baseUrl} · ${connection.version || 'Version unavailable'}
          </div>
        </div>
        ${!connection.enabled ? badge('disabled') : running ? syncOutcome('running') : queued ? syncOutcome('queued') : connection.error ? badge('failed') : connection.lastSuccessfulSync ? badge('active') : html`<span class="tag amber">Sync required</span>`}
        <button class="button small" @click=${() => this.controller.editConnection(connection)}>
          Configure
        </button>
      </div>
      ${connection.lastSuccessfulSync || connection.historyReliableSince || connection.deletionEnabled ? html`<div class="muted text-xs mt-3">Last successful import ${date(connection.lastSuccessfulSync)}${connection.historyReliableSince ? ` · Confirmed history since ${date(connection.historyReliableSince)}` : ''}${connection.deletionEnabled ? ' · Deletion enabled' : ''}</div>` : nothing}
      ${peers.length ? html`<p class="field-help mt-2">Shared media with ${peers.map((peer) => peer.name).join(', ')}</p>` : nothing}
      ${connection.error ? html`<div class="error mt-3 mb-0">${connection.error}</div>` : nothing}
      ${connection.warnings?.map((warning) => html`<div class="field-help mt-2">${warning}</div>`)}
      ${this.guidance(connection, running, queued, run?.stage)}
      <div class="connection-actions">
        ${
          connection.enabled
            ? html`<button
                class="button small ${!connection.lastSuccessfulSync && !running && !queued ? 'primary' : ''}"
                aria-label=${`${connection.error ? 'Retry sync for' : 'Sync connection for'} ${connection.name}`}
                ?disabled=${syncDisabled}
                @click=${() => {
                  void this.workspace.run(
                    () => this.controller.syncLibrary(connection.id),
                    'Import queued. View progress and results in Sync status.',
                  );
                }}
              >
                ${icon('refresh')}${running ? 'Syncing…' : queued ? 'Queued' : connection.error ? 'Retry sync' : 'Sync connection'}
              </button>`
            : nothing
        }
        <a class="connection-status-link" href="#sync">View sync status</a>
        ${
          connection.enabled
            ? html`<button
                class="button small connection-disable"
                ?disabled=${this.workspace.busy || this.workspace.session!.demo}
                @click=${() => {
                  void this.workspace.run(
                    () => this.controller.disableConnection(connection),
                    'Connection disabled; imported history is retained.',
                  );
                }}
              >
                Disable
              </button>`
            : nothing
        }
      </div>
    </div>`;
  }

  private guidance(
    connection: Connection,
    running: boolean,
    queued: boolean,
    stage?: SyncRun['stage'],
  ) {
    if (!connection.enabled) {
      return html`<div class="connection-guidance">
        <strong>This connection is disabled</strong>
        <p>
          Choose Configure, turn on Enable this connection, then save and sync to import its data.
        </p>
      </div>`;
    }
    if (running || queued) {
      return html`<div class="connection-guidance" role="status">
        <strong>${running ? 'Import in progress' : 'Waiting to import'}</strong>
        <p>
          ${running ? `${syncStage(stage ?? 'reading')}.` : 'This connection is queued.'} Follow
          progress in Sync status. The connection becomes Active after a successful import.
        </p>
      </div>`;
    }
    if (connection.error) {
      return html`<div class="connection-guidance">
        <strong>Sync needs attention</strong>
        <p>
          Review the error above and choose Configure to check your settings, then retry the sync.
        </p>
      </div>`;
    }
    if (!connection.lastSuccessfulSync) {
      return html`<div class="connection-guidance needs-sync">
        <strong>Finish setup with a sync</strong>
        <p>
          Your connection is saved. Choose Sync connection to import its data and make it Active.
        </p>
      </div>`;
    }
    return nothing;
  }
}
customElements.define('connections-panel', ConnectionsPanel);
