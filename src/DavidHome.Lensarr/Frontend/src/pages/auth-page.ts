import { html, nothing } from 'lit';
import { WorkspaceView } from '../components/workspace-view';
import { icon } from '../templates/icon';
import type { StartupController } from '../controllers/startup-controller';
export class AuthPage extends WorkspaceView {
  static properties = { ...WorkspaceView.properties, startup: { attribute: false } };
  startup?: StartupController;
  render() {
    const setup = this.workspace.session!.setupRequired;
    return html`<div class="auth-page">
      <section class="auth-art">
        <div class="brand">
          <span class="brand-logo"><i></i><i></i><i></i></span>Lensarr
        </div>
        <div>
          <div class="eyebrow" style="color:#b9dba9">A little clarity. A lot of space.</div>
          <h1>Your library.<br />Your people.<br />A clearer picture.</h1>
          <p>
            Understand what gets watched, preserve what matters, and make room for the next
            favourite.
          </p>
        </div>
        <small class="muted">Plex · Jellyfin · Tautulli · Seerr</small>
      </section>
      <section class="auth-form">
        <div class="auth-preferences">
          <theme-picker .workspace=${this.workspace} .revision=${this.revision}></theme-picker>
        </div>
        <div class="eyebrow">Media insights, at home</div>
        <h1>${setup ? 'Create your workspace' : 'Welcome back'}</h1>
        <p class="subtitle">
          ${setup ? 'Set up the first administrator to connect your library.' : 'Sign in to see your media in a new light.'}
        </p>
        ${
          this.startup && !this.startup.state?.ready
            ? html`<startup-status
                .controller=${this.startup}
                .compact=${true}
                .revision=${this.revision}
              ></startup-status>`
            : nothing
        }
        ${this.workspace.error ? html`<div class="error" role="alert">${this.workspace.error}</div>` : nothing}
        <form
          @submit=${(event: SubmitEvent) => {
            event.preventDefault();
            const data = new FormData(event.target as HTMLFormElement);
            void this.workspace.run(
              () => this.workspace.authenticate(data, setup),
              setup ? 'Workspace created.' : undefined,
            );
          }}
        >
          <div class="field">
            <label for="username">Username</label
            ><input
              id="username"
              name="username"
              autocomplete="username"
              required
              minlength="3"
              maxlength="64"
            />
          </div>
          <div class="field">
            <label for="password">Password</label
            ><input
              id="password"
              name="password"
              type="password"
              autocomplete=${setup ? 'new-password' : 'current-password'}
              required
              minlength=${setup ? '12' : '1'}
              maxlength="128"
            />
          </div>
          <button class="button primary" type="submit" ?disabled=${this.workspace.busy}>
            ${this.workspace.busy ? 'Please wait…' : setup ? 'Create workspace' : 'Sign in'}${icon('arrow')}
          </button>
        </form>
        <p class="auth-footer">
          ${this.workspace.session!.demo ? 'This is an isolated demo. Provider calls and email sending are disabled. Cleanup actions are simulated.' : 'Self-hosted insights. Your library data stays in your workspace.'}
        </p>
      </section>
    </div>`;
  }
}
customElements.define('auth-page', AuthPage);
