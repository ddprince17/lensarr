import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { icon } from '../templates/icon';

import { date } from '../utils/formatting';
export class ConnectionsPanel extends ControllerView<SettingsController> {
  render() {
    return html`<section class="card">
        <div class="card-header">
          <div>
            <h2>Platform connections</h2>
            <div class="subtitle mt-1">Credentials are encrypted in the persistent data store.</div>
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
            ? this.controller.state.connections.map(
                (c) =>
                  html`<div class="connection-card">
                    <div class="flex items-center gap-3">
                      <span class="provider-icon provider-${c.kind}"
                        >${c.kind[0].toUpperCase()}</span
                      >
                      <div class="flex-1">
                        <h3 class="mb-1">${c.name}</h3>
                        <div class="muted text-xs">
                          ${c.baseUrl} · ${c.version || 'Version unavailable'}
                        </div>
                      </div>
                      ${badge(!c.enabled ? 'disabled' : c.error ? 'failed' : c.lastSuccessfulSync ? 'active' : 'pending')}<button
                        class="button small"
                        @click=${() => {
                          this.controller.state.formConnection = {
                            ...structuredClone(c),
                            secret: '',
                          };
                          this.controller.state.probeLibraries = [];
                          void this.workspace.openModal('connection');
                        }}
                      >
                        Configure
                      </button>
                    </div>
                    <div class="muted text-xs mt-3">
                      Last import
                      ${date(c.lastSuccessfulSync)}${c.historyReliableSince ? ` · Confirmed history since ${date(c.historyReliableSince)}` : ''}${c.deletionEnabled ? ' · Deletion enabled' : ''}
                    </div>
                    ${c.error ? html`<div class="error mt-3 mb-0">${c.error}</div>` : nothing}${c.warnings?.map((w) => html`<div class="field-help mt-2">${w}</div>`)}
                    <div class="flex gap-2 mt-3">
                      <button
                        class="button small"
                        ?disabled=${this.workspace.busy || this.workspace.session!.demo}
                        @click=${() => this.workspace.run(() => this.controller.testConnection(c))}
                      >
                        Test connection</button
                      >${
                        c.enabled
                          ? html`<button
                              class="button small"
                              ?disabled=${this.workspace.busy}
                              @click=${() =>
                                this.workspace.run(
                                  () => this.controller.disableConnection(c),
                                  'Connection disabled; imported history is retained.',
                                )}
                            >
                              Disable
                            </button>`
                          : nothing
                      }
                    </div>
                  </div>`,
              )
            : empty(
                'Connect your first platform',
                'Start with Plex or Jellyfin. Add the other platforms when you need their history or community data.',
                'settings',
              )
        }
      </section>
      ${
        this.controller.state.connections.length
          ? html`<button
              class="button mt-4"
              ?disabled=${this.workspace.busy}
              @click=${() =>
                this.workspace.run(
                  () => this.controller.syncLibrary(),
                  'Import queued. Check connection health when it finishes.',
                )}
            >
              ${icon('refresh')}Sync all enabled connections
            </button>`
          : nothing
      }`;
  }
}
customElements.define('connections-panel', ConnectionsPanel);
