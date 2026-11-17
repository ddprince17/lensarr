import './listing-search';
import { html, nothing } from 'lit';
import type { KeepRequest } from '../models/keep-request';
import type { Person } from '../models/person';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { listingEmpty } from '../templates/listing-empty';
import { date } from '../utils/formatting';
import './listing-pagination';
import type { PagedListing } from '../controllers/paged-listing';
import { LightDomElement } from './light-dom-element';
export class KeepRequestsTable extends LightDomElement {
  static properties = {
    listing: { attribute: false },
    revision: { type: Number },
    requests: { attribute: false },
    people: { attribute: false },
    admin: { type: Boolean },
    busy: { type: Boolean },
    onDecision: { attribute: false },
  };
  listing?: PagedListing<KeepRequest>;
  revision = 0;
  requests: KeepRequest[] = [];
  people: Person[] = [];
  admin = false;
  busy = false;
  onDecision: (id: string, decision: string) => void = () => {};
  render() {
    if (!this.requests.length)
      return html`<section class="card">
        ${this.listing ? html`<listing-search label="Search keep requests" .listing=${this.listing} .revision=${this.revision}></listing-search>` : nothing}
        ${this.listing ? listingEmpty(this.listing, 'No keep requests', 'Requests appear here after submission. New notice emails provide a private request link when a public application URL is configured. Previously prepared emails are unchanged; linked application users can also use Reports.', 'shield') : empty('No keep requests', 'Requests appear here after submission. New notice emails provide a private request link when a public application URL is configured. Previously prepared emails are unchanged; linked application users can also use Reports.', 'shield')}
        ${this.listing ? html`<listing-pagination label="Requests" .listing=${this.listing} .revision=${this.revision}></listing-pagination>` : nothing}
      </section>`;
    return html`<section class="card">
      ${this.listing ? html`<listing-search label="Search keep requests" .listing=${this.listing} .revision=${this.revision}></listing-search>` : nothing}
      <div class="table-wrap">
        <table class="keep-requests-table" aria-label="Keep requests">
          <thead>
            <tr>
              <th>Person</th>
              <th>Reason</th>
              <th>Submitted</th>
              <th>Status</th>
              <th>Decision</th>
            </tr>
          </thead>
          <tbody>
            ${this.requests.map(
              (k) =>
                html`<tr>
                  <td>
                    ${k.personName || this.people.find((p) => p.id === k.personId)?.name || k.personId.slice(0, 12)}
                  </td>
                  <td class="whitespace-normal max-w-md">${k.reason}</td>
                  <td>${date(k.createdAt)}</td>
                  <td>${badge(k.status)}</td>
                  <td>
                    ${this.admin && k.status === 'pending' ? html`<div class="table-actions"><button class="button small" @click=${() => this.onDecision(k.id, 'accepted')}>Keep title</button><button class="button small" @click=${() => this.onDecision(k.id, 'declined')}>Decline</button></div>` : nothing}
                  </td>
                </tr>`,
            )}
          </tbody>
        </table>
      </div>
      ${this.listing ? html`<listing-pagination label="Requests" .listing=${this.listing} .revision=${this.revision}></listing-pagination>` : nothing}
    </section>`;
  }
}
customElements.define('keep-requests-table', KeepRequestsTable);
