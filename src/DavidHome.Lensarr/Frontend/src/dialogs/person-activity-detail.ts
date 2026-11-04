import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { avatar } from '../templates/avatar';
import { personMetrics } from '../templates/person-metrics';
import { watchTimeSummary } from '../templates/watch-time-summary';
import { number } from '../utils/formatting';
import '../components/person-source-details';
import '../components/person-account-details';
import '../components/person-watch-history';

export class PersonActivityDetail extends ControllerView<PeopleController> {
  override disconnectedCallback(): void {
    this.controller?.cancelActivity();
    super.disconnectedCallback();
  }
  render() {
    const s = this.controller.state;
    const report = s.activityReport;
    const person = report?.person ?? s.activityPerson;
    if (!person) return nothing;
    return html`<div class="person-activity-identity">
        ${avatar(person.name, person.avatarUrl)}
        <div>
          <h3>${person.name}</h3>
          <p class="field-help">
            ${s.activityDays ? `Last ${s.activityDays} days` : 'All recorded history'} · Combined
            linked accounts
          </p>
          <label class="field-help">
            Activity period
            <select
              aria-label="Activity period"
              .value=${s.activityDays}
              @change=${(event: Event) =>
                this.controller.changeActivityPeriod((event.target as HTMLSelectElement).value)}
            >
              <option value="">All recorded history</option>
              <option value="30">Last 30 days</option>
              <option value="90">Last 90 days</option>
              <option value="365">Last year</option>
            </select>
          </label>
        </div>
      </div>
      ${personMetrics(person)}
      <div class="person-duration-summary">${watchTimeSummary(person.watchTime)}</div>
      <div class="person-activity-tabs" role="group" aria-label="Activity sections">
        ${[
          ['history', 'Watch history'],
          ['sources', 'Sources & calculations'],
          ['accounts', 'Linked accounts'],
        ].map(
          ([key, label]) =>
            html`<button
              class="button small"
              aria-pressed=${s.activityTab === key}
              @click=${() => {
                s.activityTab = key;
              }}
            >
              ${label}
            </button>`,
        )}
      </div>
      ${s.activityError ? html`<div class="error" role="alert">${s.activityError}<button class="button small ml-3" @click=${() => void this.controller.loadActivity()}>Retry activity</button></div>` : nothing}
      ${s.activityLoading && !report ? html`<div class="people-loading" role="status"><span class="spinner sync-spinner"></span>Loading activity…</div>` : nothing}
      ${this.renderSection()}
      <div class="person-activity-footer">
        <p class="field-help">
          ${number(person.plays)} qualified plays · ${number(person.nativeHistoryPlays)} native
          records${person.providerPlayCount != null ? ` · ${number(person.providerPlayCount)} provider plays (all time)` : ''}.
          Favourites use ${person.favoriteBasis}.
        </p>
        ${this.workspace.admin ? html`<button class="button small" @click=${() => void this.controller.managePerson(person)}>Manage profile</button>` : nothing}
      </div>`;
  }
  private renderSection() {
    if (!this.controller.state.activityReport) return nothing;
    switch (this.controller.state.activityTab) {
      case 'sources':
        return html`<person-source-details
          .controller=${this.controller}
          .revision=${this.revision}
        ></person-source-details>`;
      case 'accounts':
        return html`<person-account-details
          .controller=${this.controller}
          .revision=${this.revision}
        ></person-account-details>`;
      default:
        return html`<person-watch-history
          .controller=${this.controller}
          .revision=${this.revision}
        ></person-watch-history>`;
    }
  }
}
customElements.define('person-activity-detail', PersonActivityDetail);
