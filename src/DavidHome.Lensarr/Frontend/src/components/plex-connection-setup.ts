import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { SettingsController } from '../controllers/settings-controller';

export class PlexConnectionSetup extends ControllerView<SettingsController> {
  render() {
    const setup = this.controller.plexSetup;
    const state = setup.state;
    const connection = this.controller.state.formConnection;
    if (!connection) return nothing;
    return html`<section class="notice">
      <h3>Connect with your Plex account</h3>
      <p class="field-help mb-3">
        Sign in on Plex to find your servers and set up the connection automatically.
      </p>
      <div class="flex flex-wrap gap-2">
        <button
          type="button"
          class="button"
          ?disabled=${state.busy || this.workspace.busy || this.workspace.session?.demo}
          @click=${() => {
            void setup.start();
          }}
        >
          ${state.busy ? 'Connecting…' : 'Sign in with Plex'}
        </button>
        ${state.challenge ? html`<button type="button" class="button" @click=${() => setup.cancel()}>Use manual setup</button>` : nothing}
      </div>
      ${
        state.phase === 'waiting' && state.challenge
          ? html`<p class="field-help mt-3" role="status">
              Finish signing in with your server owner's Plex account. This page will update
              automatically.
              <a href=${state.challenge.authorizationUrl} target="_blank" rel="noopener noreferrer"
                >Open Plex sign-in</a
              >
            </p>`
          : nothing
      }
      ${
        state.phase === 'ready'
          ? html`
              <div class="field mt-3">
                <label for="plex-server">Plex server</label>
                <select
                  id="plex-server"
                  .value=${connection.plexServerId || ''}
                  ?disabled=${state.busy}
                  @change=${(event: Event) => {
                    void setup.selectServer((event.target as HTMLSelectElement).value);
                  }}
                >
                  <option value="" disabled>Select your server</option>
                  ${state.servers.map((server) => html`<option value=${server.id}>${server.name}</option>`)}
                </select>
              </div>
              ${!state.servers.length ? html`<p class="field-help" role="status">No owned media servers were found. Sign in with the account that owns your Plex server.</p>` : nothing}
              ${
                connection.plexServerId
                  ? html`<p class="field-help" role="status">
                      ${state.busy ? 'Finding an address reachable from this application…' : 'Plex credential selected. Review the address and libraries, then test and save.'}
                    </p>`
                  : nothing
              }
            `
          : nothing
      }
      ${state.error ? html`<div class="error mt-3 mb-0" role="alert">${state.error}</div>` : nothing}
    </section>`;
  }
}
customElements.define('plex-connection-setup', PlexConnectionSetup);
