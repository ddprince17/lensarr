import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { avatar } from '../templates/avatar';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { plexWatchTime } from '../templates/plex-watch-time';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

import { date, number, titleCase } from '../utils/formatting';
export class PeoplePage extends ControllerView<PeopleController> {
  render() {
    return html`${heading(this.workspace.admin ? 'The people behind the plays' : 'Your viewing story', this.workspace.admin ? 'Viewing habits, favourite titles, and linked platform accounts.' : 'Your hours, favourites, and media profile.', periodPicker(this.workspace))}
      ${
        this.controller.state.people.length
          ? html`<div class="people-grid">
              ${this.controller.state.people.map(
                (p) =>
                  html`<section class="card person-card">
                    <div class="flex items-center gap-3">
                      ${avatar(p.name, p.avatarUrl)}
                      <div>
                        <h2>${p.name}</h2>
                        <div class="muted text-xs mt-1">
                          ${p.email || (p.accounts.some((a) => a.isManaged) ? 'Managed profile · No email reported' : 'No email reported')}
                        </div>
                      </div>
                    </div>
                    <div class="person-stats">
                      <div>
                        <strong>${number(p.recordedPlays)}</strong><span>Recorded plays</span>
                      </div>
                      <div title=${p.watchTime?.source ?? 'Measured sessions'}>
                        <strong>${watchHours(p.watchHours, p.watchTime)}</strong
                        ><span
                          >${p.watchTime?.estimatedPlays ? 'Watch hours (incl. estimates)' : 'Watch hours'}</span
                        >
                      </div>
                      <div>
                        <strong>${number(p.uniqueTitles)}</strong><span>Unique titles</span>
                      </div>
                    </div>
                    ${watchTimeDetails(p.watchTime)}${plexWatchTime(p.watchTime)}
                    <div class="favourite">
                      <span>Favourite movie</span>${p.favoriteMovie || 'Awaiting watch history'}
                    </div>
                    <div class="favourite">
                      <span>Favourite TV series</span
                      >${p.favoriteSeries || 'Awaiting watch history'}
                    </div>
                    <div class="field-help mb-4">
                      ${p.plays} qualified · ${p.nativeHistoryPlays} native records ·
                      ${p.providerPlayCount != null ? `${p.providerPlayCount} provider plays (all time) · ` : ''}Favourites:
                      ${p.favoriteBasis}
                    </div>
                    <div class="account-chips">
                      ${[...new Set(p.accounts.map((a) => a.provider))].map((a) => html`<span class="tag">${titleCase(a)}</span>`)}
                    </div>
                    ${p.accounts.filter((a) => a.provider === 'wizarr').map((a) => html`<div class="muted text-xs mb-4">Joined ${date(a.joinedAt)}${a.expiresAt ? ` · Expires ${date(a.expiresAt)}` : ''}</div>`)}
                    <div class="flex items-center justify-between">
                      <span class="muted text-xs">Last played ${date(p.lastPlayedAt)}</span>${
                        this.workspace.admin
                          ? html`<button
                              class="button small"
                              @click=${() => {
                                this.controller.state.formPerson = structuredClone(p);
                                this.controller.state.mergeTarget = '';
                                void this.workspace.openModal('person');
                              }}
                            >
                              Manage profile
                            </button>`
                          : nothing
                      }
                    </div>
                  </section>`,
              )}
            </div>`
          : html`<section class="card">
              ${empty('No linked people yet', this.workspace.admin ? 'Import your media-server users. Review account links when adding Tautulli, Seerr or Wizarr.' : 'Ask an administrator to link this account to your platform profile.', 'people')}
            </section>`
      }
      <div class="help-note">
        ${icon('info')}<span>
          Recorded plays combine qualified sessions and nonoverlapping native watch records. Watch
          hours include enabled Plex runtime estimates in every reporting period, marked ≈ and
          assuming full viewing. Enabled Jellyfin estimates use matched playback start/stop
          activity, marked ≈ in every period; elapsed time includes pauses and is capped at runtime
          when known. Measured sessions take precedence over overlapping estimates. Plex-reported
          all-time totals remain separate and supply headline hours when no runtime estimate
          contributes from that server. These totals cover every server library and include removed
          titles. Unidentified accounts without activity are hidden. Profiles are linked by verified
          identifiers or administrator review; similar names or emails do not increase play counts.
        </span>
      </div>`;
  }
}
customElements.define('people-page', PeoplePage);
