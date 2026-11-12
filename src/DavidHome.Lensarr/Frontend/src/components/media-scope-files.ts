import './listing-pagination';
import { html, nothing, type PropertyValues } from 'lit';
import { LightDomElement } from './light-dom-element';
import { PagedListing } from '../controllers/paged-listing';
import type { MediaPathContext } from '../models/media-path-context';
import type { MediaScopeFile } from '../models/media-scope-file';
import type { WorkspaceHost } from '../models/workspace-host';
import { readMediaFiles } from '../services/media-overview-api';
import { episodeLabel } from '../utils/episode-label';
import { size } from '../utils/formatting';

/** Instantiated only when Files opens. Scope changes cancel the old bounded file page. */
export class MediaScopeFiles extends LightDomElement {
  static properties = { scope: { attribute: false } };
  scope!: MediaPathContext;
  private signature = '';
  private listing?: PagedListing<MediaScopeFile>;
  private revision = 0;
  protected override updated(_changed: PropertyValues) {
    const identity = this.scope.rootKey + ':' + this.scope.key;
    if (identity === this.signature) return;
    this.signature = identity;
    this.listing?.cancel();
    const scope = this.scope;
    const host = {
      addController() {},
      requestUpdate: () => this.requestUpdate(),
    } as unknown as WorkspaceHost;
    this.listing = new PagedListing(
      host,
      (query, signal) => readMediaFiles(scope, query, signal),
      () => this.requestUpdate(),
    );
    this.listing.state.pageSize = 12;
    void this.listing.load();
  }
  override disconnectedCallback() {
    this.listing?.cancel();
    super.disconnectedCallback();
  }
  render() {
    const listing = this.listing;
    if (!listing) return nothing;
    return html`<section aria-label="Files in this scope" aria-busy=${listing.state.loading}>
      ${listing.state.loading ? html`<p role="status">Loading files…</p>` : nothing}
      ${listing.state.items.map(
        (entry) =>
          html`<div class="tv-file-address">
            <strong>${entry.file.path}</strong><br />${size(entry.file.sizeBytes)}
            ${this.scope.kind === 'movie' ? nothing : html` / ${episodeLabel(entry.seasonNumber, entry.episodeNumber)}`}
            <details>
              <summary>Source identity</summary>
              <p>
                Connection: ${entry.connectionId}<br />Library: ${entry.libraryId}<br />Item:
                ${entry.sourceItemId}<br />Asset: ${entry.assetIdentity}
              </p>
            </details>
          </div>`,
      )}
      ${!listing.state.loading && !listing.state.error && !listing.state.items.length ? html`<p>No current files are available for this exact scope.</p>` : nothing}
      <listing-pagination
        label="Files"
        singularLabel="File"
        .listing=${listing}
        .revision=${++this.revision}
      ></listing-pagination>
    </section>`;
  }
}
customElements.define('media-scope-files', MediaScopeFiles);
