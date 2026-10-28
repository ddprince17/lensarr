import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Media } from '../models/media';
import { MediaFilesController } from '../controllers/media-files-controller';
import { date, size } from '../utils/formatting';
import './listing-pagination';

/** Expanding a source fetches a file page instead of embedding inventories in every title row. */
export class MediaSourceFiles extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    source: { attribute: false },
    titleKey: {},
    revision: { state: true },
    opened: { state: true },
  };
  workspace!: WorkspaceHost;
  source!: Media['sources'][number];
  titleKey = '';
  private revision = 0;
  private opened = false;
  private listing?: MediaFilesController;
  override firstUpdated(): void {
    const host = {
      addController() {},
      requestUpdate: () => {
        ++this.revision;
        this.requestUpdate();
      },
    } as unknown as WorkspaceHost;
    this.listing = new MediaFilesController(host, this.titleKey, this.source.connectionId);
  }
  override disconnectedCallback(): void {
    this.listing?.cancel();
    super.disconnectedCallback();
  }
  private toggle(event: Event): void {
    this.opened = (event.target as HTMLDetailsElement).open;
    if (this.opened) void this.listing?.load();
    else this.listing?.cancel();
  }
  render() {
    return html`<details class="text-xs mb-4" @toggle=${(event: Event) => this.toggle(event)}>
      <summary>
        ${this.source.libraryName} · Item ${this.source.externalId} · Added
        ${date(this.source.sourceAddedAt)}
      </summary>
      <div class="muted mt-2 break-all">
        ${Object.entries(this.source.providerIds).map(([key, value]) => html`<span class="tag mr-2">${key}: ${value}</span>`)}
      </div>
      ${this.opened && this.listing ? html`<div aria-busy=${this.listing.state.loading}>${this.listing.state.items.map((file) => html`<p class="text-xs break-all mt-2">${file.path} · ${size(file.sizeBytes)}</p>`)}<listing-pagination label="Files" .listing=${this.listing} .revision=${this.revision}></listing-pagination></div>` : nothing}
    </details>`;
  }
}
customElements.define('media-source-files', MediaSourceFiles);
