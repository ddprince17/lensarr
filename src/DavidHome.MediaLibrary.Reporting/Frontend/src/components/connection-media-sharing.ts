import { html, nothing } from 'lit';
import type { Connection } from '../models/connection';
import type { SettingsController } from '../controllers/settings-controller';
import { icon } from '../templates/icon';
import { titleCase } from '../utils/formatting';
import { ControllerView } from './controller-view';

/** Reviewed connection sharing with the same editable search, dropdown and explicit Link interaction as accounts. */
export class ConnectionMediaSharing extends ControllerView<SettingsController> {
  static properties = {
    ...ControllerView.properties,
    query: { state: true },
    selectedId: { state: true },
    expanded: { state: true },
    showAll: { state: true },
    activeIndex: { state: true },
  };
  private query = '';
  private selectedId = '';
  private expanded = false;
  private showAll = false;
  private activeIndex = -1;
  private above = false;
  private popupHeight = 240;
  private readonly outside = (event: PointerEvent) => {
    if (!this.contains(event.target as Node)) this.close();
  };
  private readonly reposition = () => {
    if (this.expanded) {
      this.position();
      this.requestUpdate();
    }
  };
  private readonly scrolled = (event: Event) => {
    if (!(event.target instanceof Node && this.contains(event.target))) this.reposition();
  };
  override connectedCallback(): void {
    super.connectedCallback();
    document.addEventListener('pointerdown', this.outside);
    document.addEventListener('scroll', this.scrolled, true);
    window.addEventListener('resize', this.reposition);
    window.visualViewport?.addEventListener('resize', this.reposition);
  }
  override disconnectedCallback(): void {
    document.removeEventListener('pointerdown', this.outside);
    document.removeEventListener('scroll', this.scrolled, true);
    window.removeEventListener('resize', this.reposition);
    window.visualViewport?.removeEventListener('resize', this.reposition);
    super.disconnectedCallback();
  }
  private get available(): Connection[] {
    const form = this.controller.state.formConnection!;
    return this.controller.state.connections.filter(
      (connection) =>
        connection.id !== form.id &&
        ['plex', 'jellyfin'].includes(connection.kind) &&
        !(form.sharedMediaConnectionIds ?? []).includes(connection.id),
    );
  }
  private get candidates(): Connection[] {
    const query = this.query.trim().toLocaleLowerCase();
    return this.available.filter(
      (connection) =>
        this.showAll ||
        !query ||
        `${connection.name} ${connection.kind} ${connection.baseUrl}`
          .toLocaleLowerCase()
          .includes(query),
    );
  }
  private position(): void {
    const control = this.querySelector('.shared-media-picker-input')?.getBoundingClientRect();
    const dialog = this.closest('.modal')?.getBoundingClientRect();
    if (!control) return;
    const viewport = window.visualViewport;
    const top = Math.max(viewport?.offsetTop ?? 0, dialog?.top ?? 0);
    const bottom = Math.min(
      (viewport?.offsetTop ?? 0) + (viewport?.height ?? window.innerHeight),
      dialog?.bottom ?? window.innerHeight,
    );
    const below = Math.max(0, bottom - control.bottom - 12);
    const above = Math.max(0, control.top - top - 12);
    const desired = Math.min(240, Math.max(64, this.candidates.length * 68));
    this.above = below < desired && above > below;
    this.popupHeight = Math.max(40, Math.min(desired, this.above ? above : below));
  }
  private open(all: boolean): void {
    if (this.workspace.busy) return;
    this.expanded = true;
    this.showAll = all;
    this.activeIndex = -1;
    this.position();
    this.requestUpdate();
  }
  private close(): void {
    this.expanded = false;
    this.activeIndex = -1;
  }
  private choose(connection: Connection): void {
    this.selectedId = connection.id;
    this.query = connection.name;
    this.close();
    this.querySelector<HTMLInputElement>('#shared-media-search')?.focus();
  }
  private link(): void {
    if (
      !this.available.some((connection) => connection.id === this.selectedId) ||
      this.workspace.busy
    )
      return;
    this.controller.linkSharedMedia(this.selectedId);
    this.query = '';
    this.selectedId = '';
    this.close();
    this.querySelector<HTMLInputElement>('#shared-media-search')?.focus();
  }
  private keydown(event: KeyboardEvent): void {
    if (event.isComposing || this.workspace.busy) return;
    if (event.key === 'Escape' && this.expanded) {
      event.preventDefault();
      event.stopPropagation();
      this.close();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (!this.expanded) this.open(!this.query || !!this.selectedId);
      const last = this.candidates.length - 1;
      this.activeIndex =
        this.activeIndex < 0
          ? event.key === 'ArrowDown'
            ? Math.min(0, last)
            : last
          : Math.max(0, Math.min(last, this.activeIndex + (event.key === 'ArrowDown' ? 1 : -1)));
      void this.updateComplete.then(() =>
        this.querySelector(`#shared-media-choice-${this.activeIndex}`)?.scrollIntoView({
          block: 'nearest',
        }),
      );
    } else if (event.key === 'Enter') {
      event.preventDefault();
      const selected = this.candidates[this.activeIndex];
      if (this.expanded && selected) this.choose(selected);
    } else if (event.key === 'Tab') this.close();
  }
  render() {
    const form = this.controller.state.formConnection!;
    const peers = this.controller.state.connections.filter((connection) =>
      (form.sharedMediaConnectionIds ?? []).includes(connection.id),
    );
    const selected = this.available.find((connection) => connection.id === this.selectedId);
    const additional = selected
      ? this.controller
          .mediaPeers(selected)
          .filter((peer) => peer.id !== form.id && !peers.some((linked) => linked.id === peer.id))
      : [];
    const candidates = this.candidates;
    return html`<section class="shared-media-section" aria-labelledby="shared-media-heading">
      <h3 id="shared-media-heading">Shared media connections</h3>
      <p class="field-help">
        Link connections that use the same underlying media files. Matching names and extensions
        count as one file within the same movie or episode. Conflicting sizes or ambiguous names
        need review.
      </p>
      ${
        peers.length
          ? peers.map(
              (peer) =>
                html`<div class="shared-media-row" data-connection-id=${peer.id}>
                  <span class="provider-icon provider-${peer.kind}"
                    >${peer.kind[0].toUpperCase()}</span
                  >
                  <div class="shared-media-identity">
                    <strong>${peer.name}</strong
                    ><span class="muted text-xs"
                      >${titleCase(peer.kind)}${peer.enabled ? '' : ' · Disabled'}</span
                    >
                  </div>
                  <button
                    type="button"
                    class="button small"
                    aria-label=${`Remove shared-media link to ${peer.name}`}
                    ?disabled=${this.workspace.busy}
                    @click=${() => this.controller.unlinkSharedMedia(peer.id)}
                  >
                    Remove
                  </button>
                </div>`,
            )
          : html`<p class="field-help">No shared media connections.</p>`
      }
      <label for="shared-media-search" class="field-label">Find a connection to link</label>
      <div class="account-link-controls">
        <div
          class="model-picker"
          @focusout=${(event: FocusEvent) => {
            if (!this.contains(event.relatedTarget as Node | null)) this.close();
          }}
        >
          <div class="model-picker-input shared-media-picker-input">
            <input
              id="shared-media-search"
              role="combobox"
              autocomplete="off"
              placeholder="Search connections…"
              aria-autocomplete="list"
              aria-controls="shared-media-options"
              aria-expanded=${this.expanded}
              aria-describedby="shared-media-help"
              aria-activedescendant=${this.expanded && candidates[this.activeIndex] ? `shared-media-choice-${this.activeIndex}` : nothing}
              .value=${this.query}
              ?disabled=${this.workspace.busy || !this.available.length}
              @input=${(event: Event) => {
                this.query = (event.target as HTMLInputElement).value;
                this.selectedId = '';
                this.open(false);
              }}
              @keydown=${(event: KeyboardEvent) => this.keydown(event)}
            />
            <button
              type="button"
              class="button small"
              tabindex="-1"
              aria-label="Show connections to link"
              aria-expanded=${this.expanded}
              aria-controls="shared-media-options"
              ?disabled=${this.workspace.busy || !this.available.length}
              @pointerdown=${(event: PointerEvent) => event.preventDefault()}
              @click=${() => {
                const next = !this.expanded || !this.showAll;
                this.querySelector<HTMLInputElement>('input')?.focus();
                if (next) this.open(true);
                else this.close();
              }}
            >
              ${icon('chevron')}
            </button>
          </div>
          ${
            this.expanded
              ? html`<ul
                  id="shared-media-options"
                  role="listbox"
                  aria-label="Connections sharing media"
                  class="model-options ${this.above ? 'model-options-above' : ''}"
                  style=${`max-height:${this.popupHeight}px`}
                >
                  ${candidates.map(
                    (connection, index) =>
                      html`<li
                        id=${`shared-media-choice-${index}`}
                        role="option"
                        data-connection-id=${connection.id}
                        class="model-option ${this.activeIndex === index ? 'active' : ''}"
                        aria-selected=${this.selectedId === connection.id}
                        @pointerdown=${(event: PointerEvent) => event.preventDefault()}
                        @click=${() => this.choose(connection)}
                      >
                        <strong>${connection.name}</strong>
                        <div class="muted mt-1">
                          ${titleCase(connection.kind)}${connection.enabled ? '' : ' · Disabled'}
                        </div>
                      </li>`,
                  )}
                  ${candidates.length ? nothing : html`<li class="model-option muted" role="presentation">No matching connections. Try a name or platform.</li>`}
                </ul>`
              : nothing
          }
        </div>
        <button
          type="button"
          class="button"
          ?disabled=${!selected || this.workspace.busy}
          @click=${() => this.link()}
        >
          Link
        </button>
      </div>
      <p class="field-help" id="shared-media-help">
        ${!this.available.length ? 'Add another Plex or Jellyfin connection to link more servers. ' : 'Browse with the arrow or type a connection name or platform. '}${additional.length ? `Also links ${additional.map((peer) => peer.name).join(', ')} because they already share these media files. ` : ''}Changes
        apply to both sides when you save this connection.
      </p>
    </section>`;
  }
}
customElements.define('connection-media-sharing', ConnectionMediaSharing);
