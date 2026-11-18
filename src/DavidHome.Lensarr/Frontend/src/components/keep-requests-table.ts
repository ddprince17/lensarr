import './listing-search';
import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import type { KeepRequest } from '../models/keep-request';
import type { KeepDecisionEdit } from '../models/keep-decision-edit';
import type { KeepBulkDecisionEdit } from '../models/keep-bulk-decision-edit';
import type { KeepBulkDecisionResult } from '../models/keep-bulk-decision-result';
import type { KeepDecision } from '../models/keep-decision';
import { canSelectKeepRequest, maximumBulkKeepRequests } from '../services/keep-bulk-decision';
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
    onBulkDecision: { attribute: false },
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
  onEditDecision: (request: KeepRequest, decision: string, reason: string) => Promise<void> =
    async () => {};
  onBulkDecision: (
    requests: KeepRequest[],
    decision: KeepDecision,
  ) => Promise<KeepBulkDecisionResult> = async () => {
    throw new Error('Bulk keep decisions are unavailable.');
  };
  onRefresh: () => Promise<void> = async () => {};
  private readonly selected = new Map<string, KeepRequest>();
  private selectionNotice = '';

  protected override willUpdate(changedProperties: Map<PropertyKey, unknown>): void {
    if (!changedProperties.has('requests')) return;
    const visible = new Map(this.requests.map((request) => [request.id, request]));
    let removed = 0;
    for (const [id, selected] of this.selected) {
      const current = visible.get(id);
      if (
        current &&
        (!canSelectKeepRequest(current) ||
          current.decisionVersion !== selected.decisionVersion ||
          current.planRevision !== selected.planRevision)
      ) {
        this.selected.delete(id);
        removed++;
      }
    }
    if (removed > 0) {
      this.selectionNotice = `${removed} selected ${removed === 1 ? 'request changed' : 'requests changed'} and ${removed === 1 ? 'was' : 'were'} removed. Review the updated rows before selecting them again.`;
    }
  }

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

  private toggleSelection(request: KeepRequest, selected: boolean): void {
    if (selected) {
      if (!canSelectKeepRequest(request)) return;
      if (!this.selected.has(request.id) && this.selected.size >= maximumBulkKeepRequests) {
        this.selectionNotice = `Select at most ${maximumBulkKeepRequests} requests. Clear some selections first.`;
        this.requestUpdate();
        return;
      }
      this.selected.set(request.id, request);
    } else {
      this.selected.delete(request.id);
    }
    this.selectionNotice = '';
    this.requestUpdate();
  }

  private selectPage(selected: boolean): void {
    const eligible = this.requests.filter(canSelectKeepRequest);
    if (!selected) {
      for (const request of this.requests) this.selected.delete(request.id);
      this.selectionNotice = '';
      this.requestUpdate();
      return;
    }

    const additions = eligible.filter((request) => !this.selected.has(request.id));
    if (this.selected.size + additions.length > maximumBulkKeepRequests) {
      this.selectionNotice = `Selecting this page would exceed the ${maximumBulkKeepRequests}-request limit. Clear some selections first.`;
      this.requestUpdate();
      return;
    }

    for (const request of additions) this.selected.set(request.id, request);
    this.selectionNotice = '';
    this.requestUpdate();
  }

  private clearSelection(): void {
    this.selected.clear();
    this.selectionNotice = '';
    this.requestUpdate();
  }

  private openBulkDecision(decision: KeepDecision, event: Event): void {
    if (this.selected.size === 0 || this.selected.size > maximumBulkKeepRequests) return;
    const trigger = event.currentTarget as HTMLElement;
    const detail: KeepBulkDecisionEdit = {
      decision,
      requests: [...this.selected.values()],
      returnFocus: trigger,
      onSave: this.onBulkDecision,
      onSaved: () => this.clearSelection(),
      onConflict: (affectedIds) => {
        let removed = 0;
        for (const id of new Set(affectedIds)) {
          if (this.selected.delete(id)) removed++;
        }
        this.selectionNotice =
          removed > 0
            ? `${removed} affected ${removed === 1 ? 'request was' : 'requests were'} removed from selection. Review the refreshed rows before deciding again.`
            : 'The request list was refreshed. Review the selected rows before deciding again.';
        this.requestUpdate();
        return this.selected.size;
      },
      focusAfterConflict: () => {
        const focusTarget =
          this.querySelector<HTMLElement>(
            '[aria-label="Select eligible keep requests on this page"]',
          ) ?? this.querySelector<HTMLElement>('[data-keep-selection-status]');
        focusTarget?.focus();
      },
    };
    this.dispatchEvent(
      new CustomEvent<KeepBulkDecisionEdit>('keep-bulk-decision', {
        bubbles: true,
        detail,
      }),
    );
  }

  private selectionToolbar() {
    if (!this.admin) return nothing;
    const eligible = this.requests.filter(canSelectKeepRequest);
    const selectedOnPage = eligible.filter((request) => this.selected.has(request.id)).length;
    const allSelected = eligible.length > 0 && selectedOnPage === eligible.length;
    const indeterminate = selectedOnPage > 0 && selectedOnPage < eligible.length;
    const loading = this.listing?.state.loading ?? false;
    const blocked = this.busy || loading;
    const hasSelection = this.selected.size > 0;
    return html`<div class="toolbar keep-bulk-toolbar" aria-label="Bulk keep decisions">
        <label class="keep-page-selection">
          <input
            type="checkbox"
            aria-label="Select eligible keep requests on this page"
            .checked=${live(allSelected)}
            .indeterminate=${live(indeterminate)}
            ?disabled=${blocked || eligible.length === 0}
            @change=${(event: Event) => this.selectPage((event.target as HTMLInputElement).checked)}
          />
          <span>Select eligible requests on this page</span>
        </label>
        <span
          class="keep-selection-count"
          role="status"
          aria-live="polite"
          data-keep-selection-status
          tabindex="-1"
        >
          ${this.selected.size} selected across pages
        </span>
        <div class="keep-bulk-actions">
          <button
            class="button small"
            ?disabled=${blocked || !hasSelection}
            @click=${(event: Event) => this.openBulkDecision('accepted', event)}
          >
            Keep selected
          </button>
          <button
            class="button small"
            ?disabled=${blocked || !hasSelection}
            @click=${(event: Event) => this.openBulkDecision('declined', event)}
          >
            Decline selected
          </button>
          <button
            class="button small"
            data-clear-keep-selection
            ?disabled=${blocked || !hasSelection}
            @click=${() => this.clearSelection()}
          >
            Clear selection
          </button>
        </div>
      </div>
      ${this.selectionNotice ? html`<p class="keep-selection-notice" role="status" aria-live="polite">${this.selectionNotice}</p>` : nothing}`;
  }

  private selectionCell(request: KeepRequest) {
    if (!this.admin) return nothing;
    const selected = this.selected.has(request.id);
    const eligible = canSelectKeepRequest(request);
    const reasonId = `keep-selection-reason-${CSS.escape(request.id)}`;
    const reason =
      request.decisionMessage ||
      (request.status !== 'pending'
        ? 'Only pending requests can be selected.'
        : 'This request is not available for a decision.');
    return html`<td data-label="Selection">
      <label class="keep-request-select">
        <input
          type="checkbox"
          aria-label=${`Select ${request.itemTitle || 'planned item'} keep request`}
          aria-describedby=${eligible ? nothing : reasonId}
          .checked=${live(selected)}
          ?disabled=${this.busy || (!eligible && !selected)}
          @change=${(event: Event) => this.toggleSelection(request, (event.target as HTMLInputElement).checked)}
        />
        ${!eligible ? html`<span id=${reasonId} class="muted text-xs keep-selection-reason">${reason}</span>` : nothing}
      </label>
    </td>`;
  }

  render() {
    if (!this.requests.length)
      return html`<section class="card">
        ${this.listing ? html`<listing-search label="Search keep requests" .listing=${this.listing} .revision=${this.revision}></listing-search>` : nothing}
        ${this.selectionToolbar()}
        ${this.listing ? listingEmpty(this.listing, 'No keep requests', 'Requests appear here after submission. New notice emails provide a private request link when a public application URL is configured. Previously prepared emails are unchanged; linked application users can also use Reports.', 'shield') : empty('No keep requests', 'Requests appear here after submission. New notice emails provide a private request link when a public application URL is configured. Previously prepared emails are unchanged; linked application users can also use Reports.', 'shield')}
        ${this.listing ? html`<listing-pagination label="Requests" .listing=${this.listing} .revision=${this.revision}></listing-pagination>` : nothing}
      </section>`;
    return html`<section class="card">
      ${this.listing ? html`<listing-search label="Search keep requests" .listing=${this.listing} .revision=${this.revision}></listing-search>` : nothing}
      ${this.selectionToolbar()}
      <div class="table-wrap">
        <table
          class="keep-requests-table ${this.admin ? 'with-selection' : ''}"
          aria-label="Keep requests"
        >
          <thead>
            <tr>
              ${this.admin ? html`<th scope="col" data-column="selection">Selection</th>` : nothing}
              <th data-column="person">Person</th>
              <th data-column="scope">Planned scope</th>
              <th data-column="reason">Reason</th>
              <th data-column="submitted">Submitted</th>
              <th data-column="status">Status</th>
              <th data-column="decision">Decision</th>
            </tr>
          </thead>
          <tbody>
            ${this.requests.map(
              (k) =>
                html`<tr data-keep-request=${k.id}>
                  ${this.selectionCell(k)}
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
