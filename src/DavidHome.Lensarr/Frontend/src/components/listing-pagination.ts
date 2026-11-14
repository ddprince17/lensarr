import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { LightDomElement } from './light-dom-element';
import type { PagedListing } from '../controllers/paged-listing';
import { icon } from '../templates/icon';

/** The same accessible navigation and recovery controls for cards, tables and history. */
export class ListingPagination extends LightDomElement {
  static properties = {
    listing: { attribute: false },
    label: {},
    singularLabel: {},
    revision: { type: Number },
    retryable: { type: Boolean },
    reloadLabel: {},
    fixedSize: { type: Boolean },
  };
  listing!: PagedListing<unknown>;
  label = 'Results';
  singularLabel = '';
  revision = 0;
  retryable = true;
  reloadLabel = 'Start over';
  fixedSize = false;

  private async navigate(delta: number, event: Event): Promise<void> {
    const button = event.currentTarget as HTMLButtonElement;
    const focused = document.activeElement === button;
    await this.listing.navigate(delta);
    this.requestUpdate();
    await this.updateComplete;
    if (
      focused &&
      (document.activeElement === document.body || document.activeElement === button)
    ) {
      const target = button.disabled
        ? this.querySelector<HTMLElement>(
            '.listing-controls button:not(:disabled), .listing-controls select',
          )
        : button;
      target?.focus();
    }
  }

  render() {
    const s = this.listing.state;
    return html`${
        s.error
          ? html`<div class="listing-error" role="alert">
              <span>${s.error}</span
              >${this.retryable ? html`<button class="button small" @click=${() => void this.listing.load()}>Retry</button>` : nothing}<button
                class="button small"
                @click=${() => {
                  this.listing.reset();
                  void this.listing.load();
                }}
              >
                ${this.reloadLabel}
              </button>
            </div>`
          : nothing
      }
      <nav class="listing-pagination" aria-label=${`${this.label} pages`} aria-busy=${s.loading}>
        <span class="listing-status" role="status" aria-live="polite" aria-atomic="true">
          ${s.loading ? html`<span class="spinner sync-spinner" aria-hidden="true"></span> Updating…` : `${s.items.length} ${(s.items.length === 1 && this.singularLabel ? this.singularLabel : this.label).toLocaleLowerCase()} on this page`}
        </span>
        <div class="listing-controls">
          ${
            this.fixedSize
              ? nothing
              : html`<label
                  >Per page
                  <select
                    aria-label=${`${this.label} per page`}
                    .value=${live(String(s.pageSize))}
                    @change=${(event: Event) => void this.listing.resize(Number((event.target as HTMLSelectElement).value))}
                  >
                    ${[12, 24, 48, 96].map((size) => html`<option value=${size} .selected=${s.pageSize === size}>${size}</option>`)}
                  </select></label
                >`
          }
          <span class="listing-page">Page ${s.page}</span>
          <button
            class="button small"
            ?disabled=${s.loading || s.page <= 1}
            @click=${(event: Event) => void this.navigate(-1, event)}
          >
            ${icon('arrowLeft')}Previous
          </button>
          <button
            class="button small"
            ?disabled=${s.loading || !s.hasMore}
            @click=${(event: Event) => void this.navigate(1, event)}
          >
            Next${icon('arrow')}
          </button>
        </div>
      </nav>`;
  }
}
customElements.define('listing-pagination', ListingPagination);
