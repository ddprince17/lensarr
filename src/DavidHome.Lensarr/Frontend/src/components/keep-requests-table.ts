import './listing-search';
import { html, nothing } from 'lit';
import type { KeepRequest } from '../models/keep-request';
import type { KeepDecisionEdit } from '../models/keep-decision-edit';
import type { Person } from '../models/person';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { listingEmpty } from '../templates/listing-empty';
import { date } from '../utils/formatting';
import './listing-pagination';
import type { PagedListing } from '../controllers/paged-listing';
import type { ReportsState } from '../models/reports-state';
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
    onEditDecision: { attribute: false },
    onRefresh: { attribute: false },
    decisions: { attribute: false },
  };
  listing?: PagedListing<KeepRequest>;
  revision = 0;
  requests: KeepRequest[] = [];
  people: Person[] = [];
  admin = false;
  busy = false;
  decisions: ReportsState['keepDecisions'] = {};
  onDecision: (id: string, decision: string, reason?: string) => Promise<boolean> = async () =>
    false;
  onEditDecision: (
    request: KeepRequest,
    decision: string,
    reason: string,
  ) => Promise<void> = async () => {};
  onRefresh: () => Promise<void> = async () => {};

  private async save(row: KeepRequest, decision: string, reason?: string): Promise<void> {
    if (this.decisions[row.id]?.saving) return;
    const active = document.activeElement;
    if (await this.onDecision(row.id, decision, reason)) {
      await this.updateComplete;
      if (
        document.activeElement === active ||
        (document.activeElement === document.body && !active?.isConnected)
      ) {
        this.querySelector<HTMLElement>(`[data-keep-status="${CSS.escape(row.id)}"]`)?.focus();
      }
    }
  }

  private actions(row: KeepRequest) {
    if (!this.admin) return nothing;
    const progress = this.decisions[row.id];
    const saving = !!progress?.saving;
    const disabled = saving || this.busy;
    return html` ${
        row.status === 'pending' && row.canDecide
          ? html`<div class="table-actions">
              <button
                class="button small"
                ?disabled=${disabled}
                @click=${() => void this.save(row, 'accepted')}
              >
                Keep title</button
              ><button
                class="button small"
                ?disabled=${disabled}
                @click=${() => void this.save(row, 'declined')}
              >
                Decline
              </button>
            </div>`
          : row.canChangeDecision
            ? html`<button
                class="button small"
                data-keep-change=${row.id}
                ?disabled=${disabled}
                @click=${(event: Event) => {
                  const trigger = event.currentTarget as HTMLElement;
                  this.dispatchEvent(
                    new CustomEvent<KeepDecisionEdit>('keep-decision-edit', {
                      bubbles: true,
                      detail: {
                        request: row,
                        returnFocus: trigger,
                        onSave: this.onEditDecision,
                      },
                    }),
                  );
                }}
              >
                Change answer
              </button>`
            : nothing
      }
      <p class="mt-2" role="status" tabindex="-1" data-keep-status=${row.id}>
        ${saving ? 'Saving answer…' : progress?.feedback || ''}
      </p>
      ${progress?.error ? html`<div role="alert" class="notice mt-2">${progress.error}<button class="button small mt-2" ?disabled=${saving} @click=${() => void this.onRefresh()}>Refresh requests</button></div>` : nothing}
      ${row.decisionMessage ? html`<p class="muted text-xs max-w-md">${row.decisionMessage} ${row.protectionReviewUrl === '#exceptions' ? html`<a href="#exceptions">Review preservation rules</a>` : nothing}</p>` : nothing}`;
  }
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
              <th>Planned scope</th>
              <th>Reason</th>
              <th>Submitted</th>
              <th>Status</th>
              <th>Decision</th>
            </tr>
          </thead>
          <tbody>
            ${this.requests.map(
              (k) =>
                html`<tr data-keep-request=${k.id}>
                  <td data-label="Person">
                    ${k.personName || this.people.find((p) => p.id === k.personId)?.name || k.personId.slice(0, 12)}
                  </td>
                  <td data-label="Planned scope" class="whitespace-normal max-w-md">
                    ${k.itemTitle}
                    <div class="muted text-xs">${k.scopeLabel}</div>
                  </td>
                  <td data-label="Reason" class="whitespace-normal max-w-md">${k.reason}</td>
                  <td data-label="Submitted">${date(k.createdAt)}</td>
                  <td data-label="Status">${badge(k.status)}</td>
                  <td data-label="Decision">${this.actions(k)}</td>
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
