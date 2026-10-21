import { html } from 'lit';
import type { PagedListing } from '../controllers/paged-listing';
import { empty } from './empty';

/** Distinguishes a pending or failed request from a successfully empty result. */
export function listingEmpty<T>(
  listing: PagedListing<T>,
  title: string,
  description: string,
  symbol = 'library',
) {
  if (listing.state.loading)
    return html`<div class="listing-loading" role="status">
      <span class="spinner sync-spinner" aria-hidden="true"></span>Loading results…
    </div>`;
  if (listing.state.error)
    return html`<p class="field-help listing-loading">
      Results could not be loaded. Use Retry below.
    </p>`;
  return empty(title, description, symbol);
}
