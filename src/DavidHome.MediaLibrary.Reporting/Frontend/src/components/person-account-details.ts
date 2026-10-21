import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { date, number, titleCase } from '../utils/formatting';

export class PersonAccountDetails extends ControllerView<PeopleController> {
  render() {
    const report = this.controller.state.activityReport;
    if (!report) return nothing;
    return html`<p class="field-help">
        Account links identify this person across platforms. Requests and invitations are separate
        from viewing statistics.
      </p>
      ${report.person.accounts.map(
        (account, index, accounts) =>
          html`<section class="person-source">
            <div class="person-source-heading">
              <h3>${account.name || 'Unnamed account'}</h3>
              <span class="tag">${titleCase(account.provider)}</span>
            </div>
            <p class="field-help">
              ${account.email || (account.isManaged ? 'Managed profile · No email reported' : 'No email reported')}
            </p>
            ${account.provider === 'tautulli' ? html`<p class="field-help">Playback history provider. Its selected records are included with the associated media server.</p>` : nothing}
            ${account.provider === 'seerr' && accounts.findIndex((item) => item.connectionId === account.connectionId) === index ? html`<p class="field-help">${number(report.requestCounts[account.connectionId] ?? 0)} retained requests across all linked accounts on this connection, across all time. Requests do not count as watches.</p>` : nothing}
            ${account.provider === 'wizarr' ? html`<p class="field-help">Joined ${date(account.joinedAt)}${account.expiresAt ? ` · Expires ${date(account.expiresAt)}` : ''}${account.membershipStatus ? ` · ${account.membershipStatus}` : ''}. Membership does not count as playback.</p>` : nothing}
          </section>`,
      )}`;
  }
}
customElements.define('person-account-details', PersonAccountDetails);
