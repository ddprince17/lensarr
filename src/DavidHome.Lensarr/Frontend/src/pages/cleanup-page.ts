import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import { checkbox } from '../templates/checkbox';
import { field } from '../templates/field';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';

import { number, size } from '../utils/formatting';
export class CleanupPage extends ControllerView<CleanupController> {
  render() {
    const eligible = this.controller.listing.state.items.filter((x) => x.eligible);
    return html`${heading('Make room, thoughtfully', 'Review quiet titles, give people notice, and preserve the things that matter.')}
      <div class="cleanup-tab-strip">
        <div
          class="tabs cleanup-tabs"
          role="group"
          aria-label="Cleanup sections"
          @focusin=${(event: FocusEvent) => (event.target as HTMLElement).scrollIntoView({ block: 'nearest', inline: 'nearest' })}
        >
          <button
            class="tab ${this.controller.state.tab === 'candidates' ? 'active' : ''}"
            aria-pressed=${this.controller.state.tab === 'candidates'}
            @click=${() => {
              this.controller.state.tab = 'candidates';
            }}
          >
            Cleanup candidates
          </button>
          <button
            class="tab ${this.controller.state.tab === 'batches' ? 'active' : ''}"
            aria-pressed=${this.controller.state.tab === 'batches'}
            @click=${() => {
              this.controller.state.tab = 'batches';
            }}
          >
            Active plans
            ${this.controller.state.summary ? html`<span class="tag ml-1">${this.controller.state.summary.counts.active}</span>` : nothing}
          </button>
          <button
            class="tab ${this.controller.state.tab === 'history' ? 'active' : ''}"
            aria-pressed=${this.controller.state.tab === 'history'}
            @click=${() => {
              this.controller.state.tab = 'history';
            }}
          >
            History
            ${this.controller.state.summary ? html`<span class="tag ml-1">${this.controller.state.summary.counts.history}</span>` : nothing}
          </button>
          <button
            class="tab ${this.controller.state.tab === 'requests' ? 'active' : ''}"
            aria-pressed=${this.controller.state.tab === 'requests'}
            @click=${() => {
              this.controller.state.tab = 'requests';
            }}
          >
            Keep requests
            ${this.controller.state.summary ? html`<span class="tag ml-1">${this.controller.state.summary.counts.pendingKeepRequests}</span>` : nothing}
          </button>
        </div>
        <span class="cleanup-tab-overflow" aria-hidden="true">›</span>
      </div>
      ${
        ['batches', 'history'].includes(this.controller.state.tab)
          ? html`<cleanup-batches
              .controller=${this.controller}
              .revision=${this.revision}
              .history=${this.controller.state.tab === 'history'}
            ></cleanup-batches>`
          : this.controller.state.tab === 'requests'
            ? this.keepRequestsTable()
            : html`<div class="cleanup-layout">
                <section class="card policy-card">
                  <h2>Your cleanup policy</h2>
                  <form
                    @submit=${(e: SubmitEvent) => {
                      e.preventDefault();
                      void this.workspace.run(() => this.controller.previewCleanup());
                    }}
                  >
                    <div class="form-grid">
                      ${field('Inactive for at least', this.controller.state.policy.inactiveDays, (v) => this.controller.policyUpdate('inactiveDays', Number(v)), 'number', 'Days since any recorded activity', true)}
                      ${field('Minimum library age', this.controller.state.policy.minimumAgeDays, (v) => this.controller.policyUpdate('minimumAgeDays', Number(v)), 'number', 'Also protects recently added episodes', true)}
                      ${field('Maximum plays', this.controller.state.policy.maximumPlays, (v) => this.controller.policyUpdate('maximumPlays', v === '' ? null : Number(v)), 'number', 'Optional total count limit')}
                      ${field('Minimum size (GB)', this.controller.state.policy.minimumSizeBytes == null ? null : this.controller.state.policy.minimumSizeBytes / 1024 ** 3, (v) => this.controller.policyUpdate('minimumSizeBytes', v === '' ? null : Number(v) * 1024 ** 3), 'number', 'Optional estimated size threshold')}
                    </div>
                    ${checkbox('Include never-played titles', this.controller.state.policy.includeNeverPlayed, (v) => this.controller.policyUpdate('includeNeverPlayed', v))}${this.controller.state.policy.includeNeverPlayed ? field('Never-played minimum age', this.controller.state.policy.neverPlayedAgeDays, (v) => this.controller.policyUpdate('neverPlayedAgeDays', Number(v)), 'number', 'Days; based on available imported history') : nothing}
                    ${checkbox('Movies', this.controller.state.policy.kinds.includes('movie'), (v) => this.controller.policyUpdate('kinds', v ? [...this.controller.state.policy.kinds, 'movie'] : this.controller.state.policy.kinds.filter((x) => x !== 'movie')))}${checkbox('TV series, seasons and episodes', this.controller.state.policy.kinds.includes('series'), (v) => this.controller.policyUpdate('kinds', v ? [...this.controller.state.policy.kinds, 'series'] : this.controller.state.policy.kinds.filter((x) => x !== 'series')))}
                    ${field(
                      'Library IDs',
                      this.controller.state.policy.libraryIds.join(', '),
                      (v) =>
                        this.controller.policyUpdate(
                          'libraryIds',
                          v
                            .split(',')
                            .map((x) => x.trim())
                            .filter(Boolean),
                        ),
                      'text',
                      'Optional connection:library IDs; empty includes all',
                    )}
                    <button class="button primary w-full mt-3" ?disabled=${this.workspace.busy}>
                      ${icon('refresh')}Refresh preview
                    </button>
                  </form>
                  <div class="field-help mt-4">
                    Preservation rules, pending keep requests and active playback always take
                    precedence. Unconfirmed history coverage adds a review note; eligibility uses
                    imported playback history.
                  </div>
                </section>
                <div>
                  ${
                    this.controller.state.view === 'grouped'
                      ? html`<div
                          class="stats"
                          style="grid-template-columns:repeat(2,minmax(0,1fr))"
                        >
                          <lens-stat
                            label="Eligible whole titles"
                            value=${number(eligible.length)}
                            detail="After history and preservation checks"
                            symbol="cleanup"
                          ></lens-stat
                          ><lens-stat
                            label="Whole-title space"
                            value=${size(eligible.reduce((s, x) => s + (x.item.estimatedBytes ?? 0), 0))}
                            detail="Shared files counted once"
                            symbol="library"
                            accent
                          ></lens-stat>
                        </div>`
                      : nothing
                  }
                  <cleanup-candidates
                    .controller=${this.controller}
                    .revision=${this.revision}
                  ></cleanup-candidates>
                </div>
              </div>`
      }`;
  }
  private keepRequestsTable() {
    return html`<keep-requests-table
      .listing=${this.controller.keepListing}
      .revision=${this.revision}
      .requests=${this.controller.state.keepRequests}
      .people=${this.controller.people.state.people}
      .admin=${this.workspace.admin}
      .busy=${this.workspace.busy}
      .onDecision=${(id: string, decision: string) => this.controller.decideKeep(id, decision)}
    ></keep-requests-table>`;
  }
}
customElements.define('cleanup-page', CleanupPage);
