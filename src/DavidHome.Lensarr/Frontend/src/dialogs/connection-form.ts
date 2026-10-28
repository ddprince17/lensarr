import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';
import { icon } from '../templates/icon';

import type { Connection } from '../models/connection';
import { titleCase } from '../utils/formatting';
import '../components/connection-media-sharing';
export class ConnectionForm extends ControllerView<SettingsController> {
  override disconnectedCallback(): void {
    this.controller?.plexSetup.cancel();
    super.disconnectedCallback();
  }

  render() {
    const c = this.controller.state.formConnection!;
    const update = (key: keyof Connection, value: unknown) => {
      this.controller.state.formConnection = {
        ...this.controller.state.formConnection!,
        [key]: value,
      };
    };
    return html`<form
      @submit=${(e: SubmitEvent) => {
        e.preventDefault();
        void this.workspace.run(
          () => this.controller.saveConnection(c),
          c.enabled
            ? 'Connection saved. Choose Sync connection to import its data and make it Active.'
            : 'Connection saved as disabled. Choose Configure to enable it when you are ready to sync.',
        );
      }}
    >
      <div class="form-grid">
        <div class="field">
          <label for="provider">Platform</label
          ><select
            id="provider"
            ?disabled=${!!c.hasSecret || !!c.lastSuccessfulSync}
            @change=${(e: Event) => {
              this.controller.plexSetup.cancel();
              update('kind', (e.target as HTMLSelectElement).value);
              update('estimateWatchTime', false);
              update('sharedMediaConnectionIds', []);
            }}
          >
            ${['plex', 'jellyfin', 'tautulli', 'seerr', 'radarr', 'sonarr'].map((k) => html`<option value=${k} .selected=${c.kind === k}>${titleCase(k)}</option>`)}
          </select>
        </div>
        ${field('Connection name', c.name, (v) => update('name', v), 'text', `Optional. Leave blank to use ${this.controller.defaultConnectionName}.`, false, this.controller.defaultConnectionName)}
      </div>
      ${c.kind === 'plex' ? html`<plex-connection-setup .controller=${this.controller} .revision=${this.revision}></plex-connection-setup>` : nothing}
      ${field('Base URL', c.baseUrl, (v) => update('baseUrl', v), 'url', 'Include any reverse-proxy base path. Example: http://plex:32400', true)}${!c.plexSetupId ? field('API token or key', '', (v) => update('secret', v), 'password', c.hasSecret ? 'Saved. Leave blank to preserve the current credential.' : 'A media-server administrator credential is needed for complete history.') : nothing}
      ${
        !['plex', 'jellyfin'].includes(c.kind)
          ? html`<div class="field">
              <label for="associated-server">Associated media server</label
              ><select
                id="associated-server"
                @change=${(e: Event) => update('mediaServerConnectionId', (e.target as HTMLSelectElement).value || null)}
              >
                <option value="" .selected=${!c.mediaServerConnectionId}>No association</option>
                ${this.controller.state.connections.filter((x) => ['plex', 'jellyfin'].includes(x.kind)).map((x) => html`<option value=${x.id} .selected=${c.mediaServerConnectionId === x.id}>${x.name}</option>`)}
              </select>
              <div class="field-help">
                Required for Tautulli and download managers. Seerr can use stable server IDs to link
                accounts. Matching valid emails link people across connections; ambiguous accounts
                remain available for review in People.
              </div>
            </div>`
          : nothing
      }
      ${
        ['plex', 'jellyfin'].includes(c.kind)
          ? html`${field(
                'Library IDs',
                c.libraryIds.join(', '),
                (v) =>
                  update(
                    'libraryIds',
                    v
                      .split(',')
                      .map((x) => x.trim())
                      .filter(Boolean),
                  ),
                'text',
                'Comma-separated. Leave blank to import all movie and TV libraries.',
              )}${
                this.controller.state.probeLibraries.length
                  ? html`<h3>Discovered libraries</h3>
                      <div class="chips">
                        ${this.controller.state.probeLibraries.map((l) => html`<button type="button" class="chip ${c.libraryIds.includes(l.id) ? 'active' : ''}" @click=${() => update('libraryIds', c.libraryIds.includes(l.id) ? c.libraryIds.filter((x) => x !== l.id) : [...c.libraryIds, l.id])}>${l.name} · ${l.id}</button>`)}
                      </div>
                      <div class="field-help mb-4">
                        No library selection imports all available movie and TV libraries.
                      </div>`
                  : nothing
              }
              <connection-media-sharing
                .controller=${this.controller}
                .revision=${this.revision}
              ></connection-media-sharing>
              <details
                class="advanced-media-paths"
                ?open=${c.storageRoots.length > 0 && !c.sharedMediaGroupId}
              >
                <summary>Advanced: storage path mappings</summary>
                <p class="field-help">
                  Use these for folder-specific sharing. Shared-media connection links take
                  precedence over path mappings.
                </p>
                <div class="field-help mb-3">
                  Same storage ID + same relative path = same file. Paths and known sizes must
                  agree.
                </div>
                ${c.storageRoots.map(
                  (root, i) =>
                    html`<div class="root-row">
                        <input
                          aria-label="Media-server root path"
                          placeholder="/movies"
                          .value=${root.prefix}
                          @input=${(e: Event) => {
                            const roots = [...c.storageRoots];
                            roots[i] = { ...root, prefix: (e.target as HTMLInputElement).value };
                            update('storageRoots', roots);
                          }}
                        /><input
                          aria-label="Shared storage ID"
                          placeholder="nas-movies"
                          .value=${root.storageId}
                          @input=${(e: Event) => {
                            const roots = [...c.storageRoots];
                            roots[i] = { ...root, storageId: (e.target as HTMLInputElement).value };
                            update('storageRoots', roots);
                          }}
                        /><button
                          type="button"
                          class="icon-button"
                          aria-label="Remove storage mapping"
                          @click=${() =>
                            update(
                              'storageRoots',
                              c.storageRoots.filter((_, index) => index !== i),
                            )}
                        >
                          ${icon('close')}
                        </button>
                      </div>
                      ${checkbox('Case-sensitive path matching', root.caseSensitive, (v) => {
                        const roots = [...c.storageRoots];
                        roots[i] = { ...root, caseSensitive: v };
                        update('storageRoots', roots);
                      })}`,
                )}<button
                  type="button"
                  class="button small mb-5"
                  @click=${() => update('storageRoots', [...c.storageRoots, { prefix: '', storageId: '', caseSensitive: true }])}
                >
                  ${icon('plus')}Add path mapping
                </button>
              </details>`
          : nothing
      }
      ${['plex', 'jellyfin', 'tautulli'].includes(c.kind) ? html`${field('Confirmed reliable history since', c.historyReliableSince?.slice(0, 10), (v) => update('historyReliableSince', v ? new Date(v + 'T00:00:00Z').toISOString() : null), 'date', 'Optional confirmation of history coverage. Leave blank to evaluate cleanup from imported playback history.')}` : nothing}
      ${
        ['plex', 'jellyfin'].includes(c.kind)
          ? html`<h3>Watch-time estimates</h3>
              ${checkbox(c.kind === 'plex' ? 'Estimate watch hours from recorded plays' : 'Estimate watch hours from playback activity', c.estimateWatchTime ?? false, (v) => update('estimateWatchTime', v))}
              <div class="field-help mb-4">
                ${
                  c.kind === 'jellyfin'
                    ? html`Uses matched playback start and stop times from Jellyfin's native
                      activity history, marked ≈ in every reporting period. Elapsed time includes
                      pauses and is capped at the movie or episode runtime when known. Measured
                      playback takes precedence. Missing or ambiguous pairs and gaps over 12 hours
                      stay unknown. Play counters, watched flags and time connected are not
                      converted to hours. No Playback Reporting plugin is required. Sync once to
                      import native activity; the setting then takes effect immediately on imported
                      data. Estimates do not change qualified plays, completion counts or cleanup
                      decisions.`
                    : html`
                        Assumes a full movie or episode viewing for each recorded play without
                        measured duration. Measured sessions take precedence over estimates. When
                        estimates contribute, they remain included and marked ≈ in every reporting
                        period, including All recorded history. Plex-reported totals stay separately
                        labeled. Plays without a known runtime stay unknown. This does not change
                        qualified plays or cleanup decisions.
                      `
                }
              </div>`
          : nothing
      }
      ${c.kind === 'jellyfin' ? html`${checkbox('Import Jellyfin Playback Reporting history', c.importPlaybackReporting, (v) => update('importPlaybackReporting', v))}${field('Initial history import (days)', c.historyImportDays, (v) => update('historyImportDays', Number(v)), 'number', 'Lookback for native activity and optional plugin history. Only history retained by the server can be imported.')}` : nothing}
      ${c.kind === 'tautulli' ? checkbox('Use legacy API key in query string', c.legacyQueryApiKey, (v) => update('legacyQueryApiKey', v)) : nothing}
      ${checkbox('Enable this connection', c.enabled, (v) => update('enabled', v))}
      ${['plex', 'jellyfin'].includes(c.kind) ? html`${checkbox('Allow permanent media deletion through this server', c.deletionEnabled, (v) => update('deletionEnabled', v))}${checkbox('Unmonitor in Radarr / Sonarr before deletion', c.unmonitorBeforeDelete, (v) => update('unmonitorBeforeDelete', v))}${c.deletionEnabled ? html`<div class="notice">Provider deletion removes the underlying media files. Reviewed batches, confirmed notices, and fresh checks still apply.</div>` : nothing}` : nothing}
      ${c.enabled ? html`<p class="field-help mt-4">Saving checks your connection. After saving, choose Sync connection to import its data and make it Active.</p>` : nothing}
      <div class="flex justify-end gap-2 mt-5">
        <button type="button" class="button" @click=${() => this.workspace.closeModal()}>
          Cancel</button
        ><button
          class="button primary"
          ?disabled=${this.workspace.busy || this.controller.plexSetup.state.busy || this.controller.plexSetup.state.phase === 'waiting' || this.workspace.session!.demo}
        >
          ${this.workspace.busy ? 'Connecting…' : 'Test & save connection'}
        </button>
      </div>
    </form>`;
  }
}
customElements.define('connection-form', ConnectionForm);
