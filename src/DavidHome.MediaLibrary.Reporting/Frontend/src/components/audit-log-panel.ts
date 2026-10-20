import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { empty } from '../templates/empty';

export class AuditLogPanel extends ControllerView<SettingsController> {
  render() {
    return html`<section class="card">
      <div class="card-header">
        <h2>Workspace activity</h2>
        <span class="muted text-xs">Latest 250 events</span>
      </div>
      ${
        this.controller.state.audit.length
          ? html`<div class="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>When</th>
                    <th>Who</th>
                    <th>Action</th>
                    <th>Details</th>
                  </tr>
                </thead>
                <tbody>
                  ${this.controller.state.audit.map(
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
          : empty(
              'No activity recorded yet',
              'Configuration changes and cleanup decisions will appear here.',
              'log',
            )
      }
    </section>`;
  }
}
customElements.define('audit-log-panel', AuditLogPanel);
