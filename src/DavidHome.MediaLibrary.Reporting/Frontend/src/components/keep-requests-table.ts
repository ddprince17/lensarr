import { html, nothing } from 'lit';
import type { KeepRequest } from '../models/keep-request';
import type { Person } from '../models/person';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { date } from '../utils/formatting';
import { LightDomElement } from './light-dom-element';
export class KeepRequestsTable extends LightDomElement {
  static properties = {
    requests: { attribute: false },
    people: { attribute: false },
    admin: { type: Boolean },
    busy: { type: Boolean },
    onDecision: { attribute: false },
  };
  requests: KeepRequest[] = [];
  people: Person[] = [];
  admin = false;
  busy = false;
  onDecision: (id: string, decision: string) => void = () => {};
  render() {
    if (!this.requests.length)
      return html`<section class="card">
        ${empty('No keep requests', 'People can request that a title be kept from their removal notice.', 'shield')}
      </section>`;
    return html`<section class="card">
      <div class="table-wrap">
        <table>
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
                    ${this.people.find((p) => p.id === k.personId)?.name || k.personId.slice(0, 12)}
                  </td>
                  <td class="whitespace-normal max-w-md">${k.reason}</td>
                  <td>${date(k.createdAt)}</td>
                  <td>${badge(k.status)}</td>
                  <td>
                    ${this.admin && k.status === 'pending' ? html`<div class="flex gap-2"><button class="button small" @click=${() => this.onDecision(k.id, 'accepted')}>Keep title</button><button class="button small" @click=${() => this.onDecision(k.id, 'declined')}>Decline</button></div>` : nothing}
                  </td>
                </tr>`,
            )}
          </tbody>
        </table>
      </div>
    </section>`;
  }
}
customElements.define('keep-requests-table', KeepRequestsTable);
