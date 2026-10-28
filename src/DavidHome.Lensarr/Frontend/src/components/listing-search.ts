import { html } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { PagedListing } from '../controllers/paged-listing';
import { icon } from '../templates/icon';

/** Shared search treatment for growing workflow tables. */
export class ListingSearch extends LightDomElement {
  static properties = { listing: { attribute: false }, label: {}, revision: { type: Number } };
  listing!: PagedListing<unknown>;
  label = 'Search results';
  revision = 0;
  render() {
    return html`<div class="toolbar">
      <div class="search-field">
        ${icon('search')}<input
          type="search"
          aria-label=${this.label}
          placeholder=${`${this.label}…`}
          .value=${this.listing.searchTerm}
          @input=${(event: Event) => this.listing.search((event.target as HTMLInputElement).value)}
        />
      </div>
    </div>`;
  }
}
customElements.define('listing-search', ListingSearch);
