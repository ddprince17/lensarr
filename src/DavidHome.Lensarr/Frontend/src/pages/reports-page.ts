import '../components/notice-deliveries';
import '../components/listing-search';
import '../components/listing-pagination';
import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';
import { avatar } from '../templates/avatar';
import { listingEmpty } from '../templates/listing-empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';

import type { Report } from '../models/report';
import type { ReportItem } from '../models/report-item';
import type { KeepRequest } from '../models/keep-request';
import { apiUrl } from '../utils/api-url';
import { date, size, titleCase } from '../utils/formatting';
export class ReportsPage extends ControllerView<ReportsController> {
  private recipientAction(action: string): { href: string; label: string } | null {
    const actions: Record<string, { href: string; label: string }> = {
      openPeople: { href: '#people', label: 'Review people' },
      openSettings: { href: '#settings', label: 'Open settings' },
      openCleanup: { href: '#cleanup', label: 'Review cleanup plan' },
    };
    return actions[action] ?? null;
  }
  private recipientReason(reason: string): string {
    const labels: Record<string, string> = {
      accessChanged: 'Access changed since capture; review current access.',
      identityChanged: 'Captured identity changed; review the plan.',
      identityUnverified: 'Identity cannot be verified; review the plan.',
      noticesDisabled: 'Removal notices are disabled for this person.',
      accessStale: 'Library access needs a fresh verification.',
      accessUnavailable: 'Library access is not currently verified.',
      frozenSelectionUnauthorized: 'Current access does not cover the selected items.',
      missingEmail: 'No usable email address.',
      systemIdentity: 'Provider system identity.',
      administratorNoSend: 'An administrator recorded No Send.',
      exclusionChanged: 'A recorded exclusion changed; review deliveries.',
      approvalRevoked: 'A previous approval is no longer valid; review deliveries.',
      eligible: 'Current access verified.',
    };
    return labels[reason] ?? 'Review current recipient facts.';
  }
  render() {
    const noActivePlans = this.controller.hasConfirmedNoActivePlans;
    const selected = this.controller.reportListing.state.items.find(
      (x) => `${x.batchId}:${x.personId}` === this.controller.state.selectedReport,
    );
    const report = selected?.report;
    return html`${heading(
      'Give people a heads-up',
      this.workspace.admin
        ? 'Personal notices, with items related to requests first.'
        : 'See planned removals and ask to keep a favourite.',
      this.workspace.admin && !noActivePlans
        ? html`<select
              aria-label="Report batch"
              @change=${(e: Event) => {
                this.controller.selectBatch((e.target as HTMLSelectElement).value);
              }}
            >
              <option value="" .selected=${!this.controller.state.selectedBatch}>
                Select a cleanup batch
              </option>
              ${this.controller.state.batches.map((b) => html`<option value=${b.id} .selected=${b.id === this.controller.state.selectedBatch}>${b.name} · ${titleCase(b.status)}</option>`)}</select
            >${
              this.controller.state.selectedBatch &&
              this.controller.state.selectedBatchVerified &&
              this.controller.state.selectedBatchStatus === 'notices' &&
              this.controller.state.smtpConfigured &&
              !this.workspace.session!.demo
                ? html`<button
                    class="button primary"
                    ?disabled=${this.workspace.busy || this.workspace.session!.demo}
                    @click=${(event: Event) => void this.workspace.run(() => this.controller.reviewRecipients(event.currentTarget as HTMLElement))}
                  >
                    ${icon('reports')}Send notices
                  </button>`
                : nothing
            }${
              this.controller.state.selectedBatchVerified &&
              this.controller.state.selectedBatchStatus === 'notices'
                ? html`<button
                    class="button"
                    ?disabled=${this.workspace.busy}
                    @click=${(event: Event) => {
                      const trigger = event.currentTarget as HTMLElement;
                      void this.workspace.run(() => this.controller.reviewRecipients(trigger));
                    }}
                  >
                    Review recipients
                  </button>`
                : nothing
            }`
        : nothing,
    )}
    ${
      this.workspace.admin && this.controller.state.preparationProblem
        ? html`<div class="notice" role="alert">
            <p>${this.controller.state.preparationMessage}</p>
            ${this.recipientAction(this.controller.state.preparationProblem.action) ? html`<a class="button small" href=${this.recipientAction(this.controller.state.preparationProblem.action)!.href}>${this.recipientAction(this.controller.state.preparationProblem.action)!.label}</a>` : nothing}${this.controller.state.preparationProblem.action === 'refreshPlan' ? html`<button class="button small" @click=${() => void this.workspace.run(() => this.workspace.loadPage())}>Refresh plan</button>` : nothing}${
              this.controller.state.preparationProblem.action === 'reviewDeliveries'
                ? html`<button
                    class="button small"
                    @click=${() => {
                      const target = document.querySelector<HTMLElement>('notice-deliveries');
                      target?.scrollIntoView({ block: 'start' });
                      target?.focus();
                    }}
                  >
                    Review deliveries
                  </button>`
                : nothing
            }
          </div>`
        : nothing
    }
    ${
      this.workspace.admin && !noActivePlans && this.controller.state.queueSummary
        ? html`<div class="notice" role="status" aria-label="Notice preparation summary">
            <p>
              ${this.controller.state.queueSummary.queued} notices queued for SMTP.
              ${this.controller.state.queueSummary.excludedSystem} provider system profiles
              excluded; ${this.controller.state.queueSummary.excludedMissingEmail} recipients
              without a usable email excluded. ${this.controller.state.queueSummary.alreadyPrepared}
              notices were already prepared and were not resent.
            </p>
            <p>
              ${this.controller.state.queueSummary.heldReview} held for review;
              ${this.controller.state.queueSummary.heldBlocked} held for an eligibility issue;
              ${this.controller.state.queueSummary.excludedNoSend} marked Not notified.
              ${this.controller.state.queueSummary.existingNeedsReview} existing deliveries need
              review. Held or excluded does not mean delivered.
            </p>
            <a href="#settings">Open Settings for the Activity log</a>
            <button
              class="button small ml-3"
              type="button"
              @click=${() => {
                this.controller.state.queueSummary = null;
              }}
            >
              Dismiss notice summary
            </button>
          </div>`
        : nothing
    }
    ${
      this.workspace.admin && !noActivePlans
        ? html`${
              this.controller.batchListing.state.error
                ? html`<div class="notice" role="alert">
                    Active plans could not be loaded.
                    <button
                      class="button small ml-3"
                      @click=${() => void this.controller.refreshActiveBatches()}
                    >
                      Retry
                    </button>
                  </div>`
                : nothing
            }
            <div class="notice">
              Configure recipients’ email, report preference and library access in People. Review
              Seerr account links before sending notices. Sending notices does not authorize
              deletion.
              <a href="#cleanup" class="button small ml-3">Back to plans</a>
            </div>
            ${!this.controller.state.smtpConfigured ? html`<div class="notice mt-4">Email is not configured. <a href="#settings">Configure email in Settings</a>, or export these notices and send them yourself. Confirm external notices from the cleanup plan when every required recipient has been notified.</div>` : nothing}`
        : nothing
    }
    ${
      noActivePlans
        ? html`<section
            class="card reports-empty-state"
            role="status"
            aria-busy=${this.controller.batchListing.state.loading}
          >
            <h2>No active cleanup plans</h2>
            <p>Create or prepare a cleanup plan to review recipients and notices.</p>
            <a href="#cleanup" class="button small">View cleanup plans</a>
          </section>`
        : this.workspace.admin && !this.controller.state.selectedBatch
          ? html`<section class="card" role="status">
              <p>
                ${
                  this.controller.batchListing.state.loading
                    ? 'Loading active plans…'
                    : this.controller.batchListing.state.error
                      ? 'Active plans could not be loaded.'
                      : 'Select an active plan to preview its recipients.'
                }
              </p>
              <a href="#cleanup" class="button small">Back to plans</a>
            </section>`
          : this.workspace.admin || this.controller.reportListing.state.items.length
            ? html`<div class="report-layout">
                <div class="card">
                  <div class="card-header">
                    <h2>${this.workspace.admin ? 'Recipients' : 'Your notices'}</h2>
                    <span class="tag">${this.controller.reportListing.state.items.length}</span>
                  </div>
                  ${this.workspace.admin ? html`<listing-search label="Search recipients" .listing=${this.controller.reportListing} .revision=${this.revision}></listing-search>` : nothing}
                  ${
                    this.controller.reportListing.state.items.length
                      ? this.controller.reportListing.state.items.map(
                          (r) =>
                            html`<button
                              class="report-select ${this.controller.state.selectedReport === `${r.batchId}:${r.personId}` ? 'active' : ''}"
                              @click=${() => {
                                this.controller.state.selectedReport = `${r.batchId}:${r.personId}`;
                                this.controller.state.heldReview = null;
                              }}
                            >
                              <div class="flex items-center gap-3">
                                ${avatar(r.name)}
                                <div>
                                  <div class="text-xs font-medium">${r.name}</div>
                                  <div class="muted text-xs mt-1">
                                    ${r.report ? html`${r.report.requested.length} related items · ${r.report.other.length} other` : 'Preview unavailable'}
                                  </div>
                                  ${r.disposition && r.disposition !== 'eligible' ? html`<div class="field-help">${r.reason === 'administratorNoSend' ? 'Not notified' : r.disposition === 'excludable' ? 'Excluded at send' : r.disposition === 'existing' ? 'Existing delivery' : 'Needs attention'}: ${this.recipientReason(r.reason)}</div>` : nothing}
                                </div>
                              </div>
                            </button>`,
                        )
                      : listingEmpty(
                          this.controller.reportListing,
                          'No matching recipients',
                          'Try another recipient name.',
                          'people',
                        )
                  }
                  <listing-pagination
                    label="Recipients"
                    singularLabel="recipient"
                    .listing=${this.controller.reportListing}
                    .revision=${this.revision}
                    .fixedSize=${this.workspace.admin}
                  ></listing-pagination>
                </div>
                <section class="card report-paper">
                  ${
                    selected && this.workspace.admin && this.recipientAction(selected.action)
                      ? html`<div class="notice">
                          <p>${this.recipientReason(selected.reason)}</p>
                          <a
                            class="button small"
                            href=${this.recipientAction(selected.action)!.href}
                            >${this.recipientAction(selected.action)!.label}</a
                          >
                        </div>`
                      : nothing
                  }
                  ${
                    selected && this.workspace.admin && (selected.canApprove || selected.canExclude)
                      ? html` <div class="notice">
                          <p>${this.recipientReason(selected.reason)}</p>
                          ${
                            this.controller.state.heldReview &&
                            this.controller.state.heldPersonId === selected.personId
                              ? html`
                                  <p>
                                    ${this.controller.state.heldReview.authorizedItems} of
                                    ${this.controller.state.heldReview.totalItems} planned items
                                    currently authorized.
                                  </p>
                                  ${this.controller.state.heldReview.blocker ? html`<p role="alert">${this.controller.state.heldReview.blocker}</p>` : nothing}
                                  ${this.controller.state.heldReview.canApprove ? html`<button class="button small" ?disabled=${this.controller.state.heldSaving} @click=${() => void this.controller.resolveHeld(selected.personId, false)}>Approve current facts</button>` : nothing}
                                  ${
                                    this.controller.state.heldReview.canExclude
                                      ? html`<label for="held-no-send-reason"
                                            >Reason for No Send</label
                                          ><textarea
                                            id="held-no-send-reason"
                                            maxlength="1000"
                                            .value=${this.controller.state.heldReason}
                                            @input=${(event: Event) => {
                                              this.controller.state.heldReason = (
                                                event.target as HTMLTextAreaElement
                                              ).value;
                                            }}
                                          ></textarea>
                                          <p>
                                            No Send records that this recipient was not notified. It
                                            does not mean delivery or acceptance.
                                          </p>
                                          <button
                                            class="button small"
                                            ?disabled=${this.controller.state.heldSaving}
                                            @click=${() => void this.controller.resolveHeld(selected.personId, true)}
                                          >
                                            Confirm No Send
                                          </button>`
                                      : nothing
                                  }
                                  ${this.controller.state.heldError ? html`<p role="alert">${this.controller.state.heldError}</p>` : nothing}
                                `
                              : html`<button
                                  class="button small"
                                  @click=${() => void this.workspace.run(() => this.controller.openHeldReview(selected.personId))}
                                >
                                  Review recipient
                                </button>`
                          }
                        </div>`
                      : nothing
                  }
                  ${
                    report
                      ? html`<div class="flex items-center justify-between gap-3">
                            <span class="eyebrow mb-0">Planned library cleanup</span>
                            <div class="flex gap-2">
                              <a
                                class="button small"
                                href=${apiUrl(`/reports/${report.batchId}/${report.personId}/export?format=html`)}
                                >HTML${icon('download')}</a
                              ><a
                                class="button small"
                                href=${apiUrl(`/reports/${report.batchId}/${report.personId}/export?format=csv`)}
                                >CSV${icon('download')}</a
                              >
                            </div>
                          </div>
                          <p class="cleanup-guidance">
                            Plan: ${report.batchName} · Revision ${report.batchRevision}
                          </p>
                          <h2>Hello, ${report.name.split(' ')[0]}.</h2>
                          <p class="subtitle">
                            We're making space for what's next. These titles are planned for removal
                            from your libraries.
                            ${report.deleteAfter ? `Ready for final administrator review: ${date(report.deleteAfter)}. Deletion requires a separate confirmation.` : `The ${report.noticeDays}-day waiting period starts after every required notice is complete.`}
                          </p>
                          ${report.warnings.map((w) => html`<div class="notice mt-4">${w}</div>`)}${this.reportSection('Related to your requests', 'These planned items relate to your recorded Seerr requests. Each item shows the retained request scope.', report.requested, report)}${this.reportSection('Other planned items', 'Other titles in your libraries included in this plan.', report.other, report)}
                          <p class="help-note">
                            ${icon('info')}A pending keep request protects a title until an
                            administrator reviews it.
                          </p>`
                      : this.workspace.admin
                        ? this.controller.reportListing.state.items.length
                          ? html`<p class="field-help">
                              Select a recipient to preview the notice.
                            </p>`
                          : nothing
                        : nothing
                  }
                </section>
              </div>`
            : html`<section class="card">
                ${listingEmpty(this.controller.reportListing, 'No notices to show', 'Planned removal notices for your linked profile will appear here.', 'reports')}
                <listing-pagination
                  label="Notices"
                  .listing=${this.controller.reportListing}
                  .revision=${this.revision}
                ></listing-pagination>
              </section>`
    }
    ${
      this.workspace.admin && this.controller.hasActivePlanSelection
        ? html`<notice-deliveries
            tabindex="-1"
            .controller=${this.controller}
            .revision=${this.revision}
          ></notice-deliveries>`
        : nothing
    }
    ${
      !this.workspace.admin || this.controller.hasActivePlanSelection
        ? html`<div class="mt-6">
            <h2 class="mb-4">Keep requests</h2>
            ${this.keepRequestsTable()}
          </div>`
        : nothing
    }`;
  }
  private reportSection(title: string, description: string, items: ReportItem[], report: Report) {
    return html`<div class="report-section">
      <h3>${title} <span class="tag ml-1">${items.length}</span></h3>
      <div class="subtitle mb-2">${description}</div>
      ${
        items.length
          ? items.map(
              (item) =>
                html`<div class="report-item">
                  <lens-poster
                    title=${item.title}
                    .sources=${(report.artwork?.[item.itemKey] ?? []).map((image) => `/api/v1/artwork/cached/${encodeURIComponent(image.key)}?v=${encodeURIComponent(image.hash)}`)}
                    compact
                  ></lens-poster>
                  <div class="flex-1">
                    <div class="text-xs font-medium">${item.title}</div>
                    ${
                      (item.episodeLabels ?? []).length
                        ? html`<details>
                            <summary>Planned episodes (${item.episodeLabels!.length})</summary>
                            <ul>
                              ${item.episodeLabels!.map((label) => html`<li>${label}</li>`)}
                            </ul>
                          </details>`
                        : nothing
                    }
                    <div class="muted text-xs mt-1">
                      ${item.reason}${item.requestContext ? ' · ' + item.requestContext : ''}
                    </div>
                  </div>
                  ${
                    this.workspace.session!.personId === report.personId
                      ? html`<button
                          class="button small"
                          ?disabled=${this.controller.state.keepRequests.some((k) => k.batchId === report.batchId && k.itemKey === item.itemKey)}
                          @click=${() => {
                            this.controller.state.keepItem = {
                              batchId: report.batchId,
                              itemKey: item.itemKey,
                              title: item.title,
                            };
                            this.controller.state.keepReason = '';
                            void this.workspace.openModal('keep');
                          }}
                        >
                          ${icon('shield')}Ask to keep
                        </button>`
                      : html`<span class="muted text-xs">${size(item.estimatedBytes)}</span>`
                  }
                </div>`,
            )
          : html`<div class="muted text-xs py-4">No planned items in this section.</div>`
      }
    </div>`;
  }
  private keepRequestsTable() {
    return html`<keep-requests-table
      .listing=${this.controller.keepListing}
      .revision=${this.revision}
      .requests=${this.controller.state.keepRequests}
      .people=${this.controller.people.state.people}
      .admin=${this.workspace.admin}
      .busy=${this.workspace.busy}
      .decisions=${this.controller.state.keepDecisions}
      .onRefresh=${() => this.controller.refreshKeepRequests()}
      .onDecision=${(id: string, decision: string, reason?: string) => this.controller.decideKeep(id, decision, reason)}
      .onEditDecision=${async (request: KeepRequest, decision: string, reason: string) => {
        const saved = await this.controller.decideKeep(request.id, decision, reason);
        if (!saved) {
          throw new Error(
            this.controller.state.keepDecisions[request.id]?.error ||
              'The keep decision could not be saved. Refresh the requests and try again.',
          );
        }
      }}
    ></keep-requests-table>`;
  }
}
customElements.define('reports-page', ReportsPage);
