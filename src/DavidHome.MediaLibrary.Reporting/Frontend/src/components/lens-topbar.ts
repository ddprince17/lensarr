import { html, nothing } from 'lit';
import { navigation } from '../models/navigation';
import { icon } from '../templates/icon';
import { WorkspaceView } from './workspace-view';

export class LensTopbar extends WorkspaceView {
  render() {
    const current = navigation.find((x) => x.id === this.workspace.page)!;
    return html`<header class="topbar">
      <div class="topbar-heading flex items-center gap-3">
        <button
          class="icon-button mobile-menu"
          aria-label="Toggle navigation"
          @click=${() => {
            this.workspace.mobileNav = !this.workspace.mobileNav;
          }}
        >
          ${icon('menu')}
        </button>
        <div class="breadcrumb">
          <span>Workspace</span><span>/</span><strong>${current.label}</strong>
        </div>
      </div>
      <div class="topbar-actions flex items-center gap-3">
        ${this.workspace.session!.demo ? html`<span class="tag amber">Demo data</span>` : nothing}<span
          class="muted text-xs hidden sm:block"
          >${new Intl.DateTimeFormat('en', { month: 'short', day: 'numeric', year: 'numeric' }).format(new Date())}</span
        ><theme-picker .workspace=${this.workspace} .revision=${this.revision}></theme-picker>
      </div>
    </header>`;
  }
}
customElements.define('lens-topbar', LensTopbar);
