import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { SettingsController } from '../controllers/settings-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';

export class ReportingSettingsPanel extends ControllerView<SettingsController> {
  render() {
    const s = this.controller.state.settings;
    if (!s) return nothing;
    return html` <form
        class="card"
        @submit=${(e: SubmitEvent) => {
          e.preventDefault();
          void this.workspace.run(() => this.controller.saveSettings());
        }}
      >
        <section class="form-section">
          <h2>Reporting preferences</h2>
          <p class="subtitle">Set viewing thresholds and give people time to respond.</p>
          <div class="form-grid">
            ${field(
              'Sync interval (minutes)',
              s.syncMinutes,
              (v) => {
                s.syncMinutes = Number(v);
              },
              'number',
              'Between 5 minutes and 24 hours',
              true,
            )}${field(
              'Minimum active play (seconds)',
              s.minimumPlaySeconds,
              (v) => {
                s.minimumPlaySeconds = Number(v);
              },
              'number',
              'Default: 120 seconds; native records remain separate',
              true,
            )}${field(
              'Notice period (days)',
              s.noticeDays,
              (v) => {
                s.noticeDays = Number(v);
              },
              'number',
              'Starts when all notices are accepted or manually confirmed',
              true,
            )}${field(
              'Public application URL',
              s.applicationUrl,
              (v) => {
                s.applicationUrl = v;
              },
              'url',
              s.applicationUrlManaged
                ? 'Managed by server configuration (Reporting__ApplicationUrl). Change it there and restart the application.'
                : 'Used for authenticated keep-request links',
              false,
              '',
              s.applicationUrlManaged,
            )}
          </div>
          ${checkbox('Require confirmed notices before deletion', s.requireNotices, (v) => {
            s.requireNotices = v;
            this.workspace.requestUpdate();
          })}
        </section>
        <section class="form-section">
          <h2>Email delivery</h2>
          <p class="subtitle">
            SMTP with STARTTLS or TLS. You can also export personalized HTML and CSV notices.
          </p>
          <div class="form-grid">
            ${field('SMTP host', s.smtp.host, (v) => {
              s.smtp.host = v;
            })}${field(
              'SMTP port',
              s.smtp.port,
              (v) => {
                s.smtp.port = Number(v);
              },
              'number',
            )}
            <div class="field">
              <label for="smtp-security">Transport security</label
              ><select
                id="smtp-security"
                .value=${s.smtp.security}
                @change=${(e: Event) => {
                  s.smtp.security = (e.target as HTMLSelectElement).value;
                }}
              >
                <option value="starttls">STARTTLS (usually port 587)</option>
                <option value="ssl">TLS on connect (usually port 465)</option>
              </select>
            </div>
            ${field('SMTP username', s.smtp.username, (v) => {
              s.smtp.username = v;
            })}${field(
              'SMTP password',
              s.smtp.password ?? '',
              (v) => {
                s.smtp.password = v;
              },
              'password',
              s.smtp.hasPassword ? 'Saved. Leave blank to keep the current password.' : '',
            )}${field(
              'Sender email',
              s.smtp.fromAddress,
              (v) => {
                s.smtp.fromAddress = v;
              },
              'email',
            )}${field('Sender name', s.smtp.fromName, (v) => {
              s.smtp.fromName = v;
            })}
          </div>
          ${checkbox(
            'Allow self-signed SMTP certificates',
            s.smtp.allowSelfSignedCertificates,
            (v) => {
              s.smtp.allowSelfSignedCertificates = v;
              this.workspace.requestUpdate();
            },
          )}
          <p class="field-help">
            Trusts self-signed certificates from this SMTP server. Hostname and expiry checks still
            apply.
          </p>
        </section>
        <div class="form-section flex justify-end">
          <button class="button primary" ?disabled=${this.workspace.busy}>
            Save reporting settings
          </button>
        </div>
      </form>
      <form
        class="card mt-6"
        @submit=${(e: SubmitEvent) => {
          e.preventDefault();
          void this.workspace.run(async () => {
            await this.controller.testSmtp();
            await this.workspace.updateComplete;
            await this.updateComplete;
            this.querySelector('#smtp-test-feedback')?.scrollIntoView({ block: 'nearest' });
          });
        }}
      >
        <section class="form-section">
          <h2>Test email delivery</h2>
          <p class="subtitle">
            Send a test email using the SMTP settings above without saving them. A blank password
            uses the saved password.
          </p>
          <div class="form-grid">
            ${field(
              'Test recipient email',
              this.controller.state.smtpTestRecipient,
              (v) => {
                this.controller.state.smtpTestRecipient = v;
              },
              'email',
              'Use an inbox you can check to confirm delivery.',
              true,
            )}
          </div>
          <div id="smtp-test-feedback" aria-atomic="true">
            ${
              this.controller.state.smtpTestError
                ? html`<div class="error" role="alert">
                    <strong>Test email failed</strong>
                    <p class="whitespace-pre-wrap break-words">
                      ${this.controller.state.smtpTestError}
                    </p>
                    <p>Update the settings above, then retry the test with the current values.</p>
                  </div>`
                : nothing
            }
            ${
              this.controller.state.smtpTestMessage
                ? html`<div class="success" role="status">
                    ${this.controller.state.smtpTestMessage}
                  </div>`
                : nothing
            }
            <button
              type="submit"
              class="button secondary"
              ?disabled=${this.workspace.busy || this.controller.state.smtpTesting}
            >
              ${
                this.controller.state.smtpTesting
                  ? 'Sending test email…'
                  : this.controller.state.smtpTestError
                    ? 'Retry test email'
                    : 'Send test email'
              }
            </button>
          </div>
        </section>
      </form>`;
  }
}
customElements.define('reporting-settings-panel', ReportingSettingsPanel);
