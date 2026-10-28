import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { heading } from '../templates/heading';

export class SettingsPage extends ControllerView<SettingsController> {
  render() {
    return html`${heading('Your workspace, connected', 'Connect your platforms and set preferences for your community.')}
      <div class="tabs">
        ${[
          ['connections', 'Connections'],
          ['reporting', 'Reporting & email'],
          ['ai', 'AI assistance'],
          ['accounts', 'Access & accounts'],
          ['audit', 'Activity log'],
        ].map(
          ([id, label]) =>
            html`<button
              class="tab ${this.controller.state.tab === id || (!['connections', 'reporting', 'ai', 'accounts', 'audit'].includes(this.controller.state.tab) && id === 'connections') ? 'active' : ''}"
              @click=${() => {
                this.controller.state.tab = id;
              }}
            >
              ${label}
            </button>`,
        )}
      </div>
      <div class="settings-layout">
        <div>
          ${this.controller.state.tab === 'reporting' ? html`<reporting-settings-panel .controller=${this.controller} .revision=${this.revision}></reporting-settings-panel>` : this.controller.state.tab === 'ai' ? html`<ai-settings-panel .controller=${this.controller} .revision=${this.revision}></ai-settings-panel>` : this.controller.state.tab === 'accounts' ? html`<local-accounts-panel .controller=${this.controller} .revision=${this.revision}></local-accounts-panel>` : this.controller.state.tab === 'audit' ? html`<audit-log-panel .controller=${this.controller} .revision=${this.revision}></audit-log-panel>` : html`<connections-panel .controller=${this.controller} .revision=${this.revision}></connections-panel>`}
        </div>
        <aside class="card side-info">
          <h3>Connect once. Count once.</h3>
          <p>
            Plex and Jellyfin supply your catalog. Tautulli and Jellyfin Playback Reporting add
            detailed viewing history. Seerr connects requests to people. Wizarr adds invitation and
            membership insights.
          </p>
          <h3>Same files on several servers?</h3>
          <p>
            Link Plex and Jellyfin under Shared media connections. Matching filenames and extensions
            identify the same file within a movie or episode, even when folder paths differ. Remove
            a link whenever the servers use separate copies. Advanced path mappings remain available
            for folder-specific sharing.
          </p>
          <h3>History needs context</h3>
          <p>
            Confirm the earliest reliable history date from your providers. Retention, outages, or
            manual counter changes can leave gaps. Unknown or shorter coverage adds a review note;
            cleanup can still use the imported playback history.
          </p>
          <h3>Downloads & monitoring</h3>
          <p>
            Optional Radarr and Sonarr connections can unmonitor reviewed items before deletion to
            prevent automatic reacquisition.
          </p>
        </aside>
      </div>`;
  }
}
customElements.define('settings-page', SettingsPage);
