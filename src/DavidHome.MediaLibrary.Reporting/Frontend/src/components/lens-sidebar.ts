import { html, nothing } from 'lit';
import { navigation } from '../models/navigation';
import { avatar } from '../templates/avatar';
import { icon } from '../templates/icon';
import { WorkspaceView } from './workspace-view';
export class LensSidebar extends WorkspaceView {
  render() {
    return html`<aside
      class="sidebar ${this.workspace.mobileNav ? 'open' : ''}"
      aria-label="Main navigation"
    >
      <a class="brand" href="#dashboard"
        ><span class="brand-logo"><i></i><i></i><i></i></span>Library Lens</a
      >
      <div class="nav-caption">Your workspace</div>
      <nav>
        ${navigation.filter((x) => !x.admin || this.workspace.admin).map((x) => html`<a href=${'#' + x.id} class="nav-link ${this.workspace.page === x.id ? 'active' : ''}" aria-current=${this.workspace.page === x.id ? 'page' : nothing}>${icon(x.icon)}${x.label}${x.admin && x.id === 'cleanup' ? html`<span class="nav-badge">ADMIN</span>` : nothing}</a>`)}
      </nav>
      <div class="sidebar-bottom">
        <div class="server-status">
          <span class="status-dot"></span
          >${this.workspace.session!.demo ? 'Demo workspace' : this.workspace.status?.running ? 'Updating your library' : 'Your media, in focus'}
        </div>
        <div class="profile">
          ${avatar(this.workspace.session!.username)}
          <div class="flex-1">
            ${this.workspace.session!.username}<small
              >${this.workspace.admin ? 'Administrator' : 'Community member'}</small
            >
          </div>
          <button
            class="icon-button"
            aria-label="Sign out"
            @click=${() => this.workspace.run(() => this.workspace.logout())}
          >
            ${icon('logout')}
          </button>
        </div>
      </div>
    </aside>`;
  }
}
customElements.define('lens-sidebar', LensSidebar);
