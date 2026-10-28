import './listing-search';
import './listing-pagination';
import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { listingEmpty } from '../templates/listing-empty';

export class AuditLogPanel extends ControllerView<SettingsController> {
  render() {
    return html`<section class="card">
      <div class="card-header">
        <h2>Workspace activity</h2>
        <span class="muted text-xs">Recorded workspace events</span>
      </div>
      <listing-search
        label="Search activity"
        .listing=${this.controller.auditListing}
        .revision=${this.revision}
      ></listing-search>
      ${
        this.controller.auditListing.state.items.length
          ? html`<div class="table-wrap">
              <table class="audit-table" aria-label="Workspace activity">
                <thead>
                  <tr>
                    <th>When</th>
                    <th>Who</th>
                    <th>Action</th>
                    <th>Details</th>
                  </tr>
                </thead>
                <tbody>
                  ${this.controller.auditListing.state.items.map(
                    (a) =>
                      html`<tr>
                        <td>${new Date(a.at).toLocaleString()}</td>
                        <td>${a.actor}</td>
                        <td><span class="tag">${a.action}</span></td>
                        <td class="whitespace-normal max-w-md">${a.detail}</td>
                      </tr>`,
                  )}
                </tbody>
              </table>
            </div>`
          : listingEmpty(
              this.controller.auditListing,
              'No activity recorded yet',
              'Configuration changes and cleanup decisions will appear here.',
              'log',
            )
      }
      <listing-pagination
        label="Events"
        .listing=${this.controller.auditListing}
        .revision=${this.revision}
      ></listing-pagination>
    </section>`;
  }
}
customElements.define('audit-log-panel', AuditLogPanel);
