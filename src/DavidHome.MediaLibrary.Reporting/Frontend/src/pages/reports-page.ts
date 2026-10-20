import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { ReportsController } from '../controllers/reports-controller';
import { avatar } from '../templates/avatar';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';

import type { Report } from '../models/report';
import type { ReportItem } from '../models/report-item';
import { apiUrl } from '../utils/api-url';
import { date, size, titleCase } from '../utils/formatting';
export class ReportsPage extends ControllerView<ReportsController> {
  render() {
    const report = this.controller.state.reports.find(
      (x) => `${x.batchId}:${x.personId}` === this.controller.state.selectedReport,
    );
    return html`${heading(
      'Give people a heads-up',
      this.workspace.admin
        ? 'Personal notices, with their requested titles first.'
        : 'See planned removals and ask to keep a favourite.',
      this.workspace.admin
        ? html`<select
              aria-label="Report batch"
              .value=${this.controller.state.selectedBatch}
              @change=${(e: Event) => {
                this.controller.state.selectedBatch = (e.target as HTMLSelectElement).value;
                void this.workspace.loadPage();
              }}
            >
              <option value="">Select a cleanup batch</option>
              ${this.controller.state.batches.map((b) => html`<option value=${b.id}>${b.name} · ${titleCase(b.status)}</option>`)}</select
            >${
              this.controller.state.selectedBatch
                ? html`<button
                    class="button primary"
                    ?disabled=${this.workspace.busy || this.workspace.session!.demo}
                    @click=${() =>
                      this.workspace.confirm(
                        'Send the approved notices?',
                        'This queues a personalized email for every recipient captured when the batch was approved. SMTP acceptance starts the notice period when all recipients are confirmed.',
                        'SEND NOTICES',
                        () => this.controller.sendNotices(),
                      )}
                  >
                    ${icon('reports')}Send notices
                  </button>`
                : nothing
            }`
        : nothing,
    )}
    ${this.workspace.admin && this.controller.people.state.people.some((p) => !p.reportEnabled || !p.libraryAccessConfirmed || !p.email) ? html`<div class="notice">Configure each person's email, report preference, and confirmed library access in People. Review Seerr account links to categorize explicit requests correctly.</div>` : nothing}
    ${
      this.controller.state.reports.length
        ? html`<div class="report-layout">
            <div class="card">
              <div class="card-header">
                <h2>${this.workspace.admin ? 'Recipients' : 'Your notices'}</h2>
                <span class="tag">${this.controller.state.reports.length}</span>
              </div>
              ${this.controller.state.reports.map(
                (r) =>
                  html`<button
                    class="report-select ${this.controller.state.selectedReport === `${r.batchId}:${r.personId}` ? 'active' : ''}"
                    @click=${() => {
                      this.controller.state.selectedReport = `${r.batchId}:${r.personId}`;
                    }}
                  >
                    <div class="flex items-center gap-3">
                      ${avatar(r.name)}
                      <div>
                        <div class="text-xs font-medium">${r.name}</div>
                        <div class="muted text-xs mt-1">
                          ${r.requested.length} requested · ${r.other.length} other
                        </div>
                      </div>
                    </div>
                  </button>`,
              )}
            </div>
            <section class="card report-paper">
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
                      <h2>Hello, ${report.name.split(' ')[0]}.</h2>
                      <p class="subtitle">
                        We're making space for what's next. These titles are planned for removal
                        from your libraries.
                        ${report.deleteAfter ? `Earliest deletion: ${date(report.deleteAfter)}.` : 'The plan is awaiting approval and its notice period.'}
                      </p>
                      ${report.warnings.map((w) => html`<div class="notice mt-4">${w}</div>`)}${this.reportSection('Items you requested', 'These titles match your explicit requests in Seerr.', report.requested, report)}${this.reportSection('Other planned items', 'Other titles in your libraries included in this plan.', report.other, report)}
                      <p class="help-note">
                        ${icon('info')}A pending keep request protects a title until an
                        administrator reviews it.
                      </p>`
                  : nothing
              }
            </section>
          </div>`
        : html`<section class="card">
            ${empty('No notices to show', this.workspace.admin ? 'Create a cleanup batch and enable reports for its recipients in People.' : 'Approved removal notices for your linked profile will appear here.', 'reports')}
          </section>`
    }
    ${
      this.workspace.admin && this.controller.state.deliveries.length
        ? html`<section class="card mt-6">
            <div class="card-header">
              <h2>Email acceptance</h2>
              <span class="muted text-xs">SMTP acceptance does not confirm inbox delivery</span>
            </div>
            <div class="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>Recipient</th>
                    <th>Status</th>
                    <th>Accepted</th>
                    <th>Details</th>
                  </tr>
                </thead>
                <tbody>
                  ${this.controller.state.deliveries.map(
                    (d) =>
                      html`<tr>
                        <td>${d.recipient}</td>
                        <td>${badge(d.status)}</td>
                        <td>${date(d.sentAt)}</td>
                        <td class="whitespace-normal">${d.error || '—'}</td>
                      </tr>`,
                  )}
                </tbody>
              </table>
            </div>
          </section>`
        : nothing
    }
    ${
      this.controller.state.keepRequests.length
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
                  <lens-poster title=${item.title} compact></lens-poster>
                  <div class="flex-1">
                    <div class="text-xs font-medium">${item.title}</div>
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
      .requests=${this.controller.state.keepRequests}
      .people=${this.controller.people.state.people}
      .admin=${this.workspace.admin}
      .busy=${this.workspace.busy}
      .onDecision=${(id: string, decision: string) => this.controller.decideKeep(id, decision)}
    ></keep-requests-table>`;
  }
}
customElements.define('reports-page', ReportsPage);
