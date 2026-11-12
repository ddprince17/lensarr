import { html, nothing, type PropertyValues } from 'lit';
import { LightDomElement } from './light-dom-element';
import { MediaRequestersController } from '../controllers/media-requesters-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { MediaPathContext } from '../models/media-path-context';
import type { MediaRequestSource } from '../models/media-request-source';
import { date } from '../utils/formatting';
import { requestContext } from '../templates/request-context';
import './listing-pagination';
import '../requesters.css';

/** Self-contained root-title request history for Library and Cleanup media details. */
export class MediaRequesters extends LightDomElement {
  static properties = { scope: { attribute: false }, titleKey: {}, revision: { state: true } };
  titleKey = '';
  scope?: MediaPathContext;
  private revision = 0;
  private listing?: MediaRequestersController;

  override connectedCallback(): void {
    super.connectedCallback();
    if (this.listing) void this.listing.load();
  }

  override updated(changed: PropertyValues): void {
    if (!changed.has('titleKey') && !changed.has('scope')) return;
    this.listing?.cancel();
    this.listing = undefined;
    if (!this.titleKey) return;
    const host = {
      addController() {},
      requestUpdate: () => {
        ++this.revision;
      },
    } as unknown as WorkspaceHost;
    this.listing = new MediaRequestersController(host, this.titleKey, this.scope);
    void this.listing.load();
  }

  override disconnectedCallback(): void {
    this.listing?.cancel();
    super.disconnectedCallback();
  }

  private sourceDescription(source: MediaRequestSource): string {
    switch (source.state) {
      case 'current':
        return `Last imported ${date(source.lastSuccessfulSync)}`;
      case 'stale':
        return `Import is out of date · Last success ${date(source.lastSuccessfulSync)}`;
      case 'unavailable':
        return source.lastSuccessfulSync
          ? `Import unavailable · Last success ${date(source.lastSuccessfulSync)}`
          : 'Import unavailable · No successful import';
      case 'notImported':
        return 'No successful import yet';
      case 'disabled':
        return 'Connection disabled · Retained evidence only';
      case 'incomplete':
        return `Import may be incomplete · Last success ${date(source.lastSuccessfulSync)}`;
    }
  }

  render() {
    const listing = this.listing;
    const report = listing?.report;
    if (!listing || (report && !report.sources.length)) return nothing;
    const state = listing.state;
    return html`<section
      class="report-section requester-section"
      aria-label=${this.scope?.kind === 'episode' ? 'Related requests' : 'Requested by'}
      aria-busy=${state.loading}
    >
      <h3>${this.scope?.kind === 'episode' ? 'Related requests' : 'Requested by'}</h3>
      <p class="field-help">
        Retained Seerr requests, across all dates. Request status may have changed since it was last
        seen.
      </p>
      ${
        report
          ? html`
              <ul class="requester-sources" aria-label="Seerr import sources">
                ${report.sources.map((source) => html`<li><strong>${source.name}</strong><span>${this.sourceDescription(source)}</span></li>`)}
              </ul>
              ${
                !report.hasProviderIds
                  ? html`<p class="field-help">
                      This title has no matching provider IDs. Retained requests cannot be
                      attributed.
                    </p>`
                  : state.items.length
                    ? html` <ul class="requester-list" aria-label="Retained requests">
                        ${state.items.map(
                          (request) =>
                            html`<li class="requester-row">
                              <div class="requester-identity">
                                ${request.personId && request.name ? html`<button class="requester-person" @click=${() => this.dispatchEvent(new CustomEvent('requester-person', { detail: request.personId, bubbles: true }))} aria-label=${`View ${request.name} in People`}>${request.name}</button>` : html`<strong>${request.name || 'Requester unavailable'}</strong>`}
                                ${request.identity === 'unmapped' ? html`<span class="field-help">Seerr name · No linked People profile</span>` : request.identity === 'unavailable' ? html`<span class="field-help">Requester identity was not retained or is no longer available.</span>` : nothing}
                              </div>
                              <div class="requester-context">
                                <span
                                  >${requestContext(report.kind, request.seasons)}${request.is4K ? ' · 4K' : ''}</span
                                >
                                <span class="field-help"
                                  >${request.requestedAt ? `Requested ${date(request.requestedAt)}` : 'Request date unavailable'}
                                  ·
                                  ${report.sources.find((source) => source.connectionId === request.connectionId)?.name || 'Seerr'}</span
                                >
                                <span class="field-help"
                                  >${request.lastObservedAt ? `Last seen ${date(request.lastObservedAt)}` : 'Last seen date unavailable'}</span
                                >
                              </div>
                              <span class="tag requester-status">${request.status}</span>
                            </li>`,
                        )}
                      </ul>`
                    : !state.loading && !state.error
                      ? html`<p class="field-help">
                          No matching request is retained for this scope. This does not mean nobody
                          requested it.
                        </p>`
                      : nothing
              }
              ${report.kind === 'series' ? html`<p class="field-help">Season requests apply only to the seasons listed. Series request records do not establish episode-level requests.</p>` : nothing}
            `
          : nothing
      }
      ${state.loading && !report ? html`<p class="field-help" role="status"><span class="spinner sync-spinner" aria-hidden="true"></span> Loading retained requests…</p>` : nothing}
      ${state.error && !report ? html`<p class="field-help">Requester information is unavailable. Media details are still available.</p>` : nothing}
      ${!report || state.items.length || state.error ? html`<listing-pagination label="Requests" singularLabel="request" .listing=${listing} .revision=${this.revision}></listing-pagination>` : nothing}
    </section>`;
  }
}
customElements.define('media-requesters', MediaRequesters);
