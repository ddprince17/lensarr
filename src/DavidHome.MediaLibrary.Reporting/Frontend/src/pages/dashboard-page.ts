import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { DashboardController } from '../controllers/dashboard-controller';
import { avatar } from '../templates/avatar';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';
import { periodPicker } from '../templates/period-picker';
import { plexWatchTime } from '../templates/plex-watch-time';
import { watchHours, watchTimeDetails } from '../templates/watch-hours';

import { date, number, size } from '../utils/formatting';
export class DashboardPage extends ControllerView<DashboardController> {
  render() {
    const d = this.controller.state.dashboard;
    if (!d)
      return empty('Your overview is waiting', 'Connect a media server in Settings to begin.');
    const eligible = this.controller.state.candidates.filter((x) => x.eligible);
    const estimates = d.timeline.some((x) => x.estimatedPlays > 0);
    const duration = d.measuredSessions > 0 || estimates;
    const activityLabel = duration
      ? estimates
        ? 'Watch hours, including estimates'
        : 'Measured watch hours over time'
      : 'Recorded plays over time';
    const values = d.timeline.map((x) =>
      duration ? x.hours + (x.estimatedHours ?? 0) : x.plays + x.native,
    );
    const max = Math.max(...values, 1);
    return html`${heading(
        'A clearer view of your library',
        'The stories your community keeps coming back to.',
        html`${periodPicker(this.workspace)}${
          this.workspace.admin
            ? html`<button
                class="button"
                ?disabled=${this.workspace.busy}
                @click=${() =>
                  this.workspace.run(
                    () => this.controller.syncLibrary(),
                    'Library refresh queued. Insights update when the import completes.',
                  )}
              >
                ${icon('refresh')}Sync library
              </button>`
            : nothing
        }`,
      )}
      ${d.warnings.length ? html`<div class="notice">${d.warnings.join(' · ')}. Review connection health in Settings.</div>` : nothing}
      <div class="stats">
        <lens-stat
          label="Library titles"
          value=${number(d.movies + d.series)}
          detail=${`${number(d.movies)} movies · ${number(d.series)} TV series`}
          symbol="library"
        ></lens-stat
        ><lens-stat
          label="Recorded plays"
          value=${number(d.recordedPlays)}
          detail=${`${number(d.plays)} qualified · ${number(d.nativeHistoryPlays)} native records`}
          symbol="play"
          accent
        ></lens-stat
        ><lens-stat
          label="Time well spent"
          value=${d.watchHours == null ? '—' : `${d.watchTime?.estimatedPlays ? '≈ ' : ''}${number(d.watchHours)} hrs`}
          detail=${d.watchTime?.source ?? `${number(d.measuredSessions)} sessions with measured duration`}
          symbol="clock"
        ></lens-stat
        ><lens-stat
          label="Active viewers"
          value=${number(d.uniqueViewers)}
          detail="Unique linked people in this period"
          symbol="people"
        ></lens-stat>
      </div>
      ${watchTimeDetails(d.watchTime)}${plexWatchTime(d.watchTime)}
      <div class="dashboard-middle">
        <section class="card">
          <div class="card-header">
            <div>
              <h2>Viewing activity</h2>
              <div class="subtitle mt-1">${activityLabel}</div>
            </div>
            <span class="legend"
              ><i></i
              >${duration ? (estimates ? 'Hours (incl. estimates)' : 'Watch hours') : 'Recorded plays'}</span
            >
          </div>
          <div class="card-body">
            <div
              class="chart"
              role="img"
              aria-label=${d.timeline.map((x) => `${x.date}: ${duration ? `${number(x.hours)} measured hours, ${number(x.estimatedHours ?? 0)} estimated hours` : `${number(x.plays + x.native)} recorded plays`}`).join('; ')}
            >
              ${d.timeline.map((x, index) => html`<div class="chart-column" style=${`height:${Math.max((values[index] / max) * 95, 2)}%`} title=${`${date(x.date)} · ${number(x.hours)} measured hrs · ${number(x.estimatedHours ?? 0)} estimated hrs · ${x.plays + x.native} recorded plays`}></div>`)}
            </div>
            <div class="chart-labels">
              <span>${date(d.timeline[0]?.date)}</span
              ><span>${date(d.timeline[Math.floor(d.timeline.length / 2)]?.date)}</span
              ><span>Today</span>
            </div>
          </div>
        </section>
        <section class="card">
          <div class="card-header">
            <h2>
              ${this.workspace.admin ? 'Your most active viewers' : 'Your viewing highlights'}
            </h2>
            <a href="#people" class="button small"
              >View ${this.workspace.admin ? 'people' : 'stats'}${icon('arrow')}</a
            >
          </div>
          <div class="card-body">
            ${(this.workspace.admin ? d.topPeople : d.personal ? [d.personal] : []).map(
              (p) =>
                html`<div class="viewer-row">
                  ${avatar(p.name, p.avatarUrl)}
                  <div>
                    <div class="viewer-name">${p.name}</div>
                    <div class="viewer-detail">
                      ${number(p.recordedPlays)} recorded plays · ${number(p.uniqueTitles)} titles
                    </div>
                  </div>
                  <span class="viewer-hours"
                    >${watchHours(p.watchHours, p.watchTime, ' hrs')}${p.watchTime?.estimatedPlays ? html`<small class="block muted text-xs">Includes estimates</small>` : nothing}</span
                  >
                </div>`,
            )}${(this.workspace.admin ? d.topPeople.length === 0 : !d.personal) ? empty('No viewing history yet', this.workspace.admin ? 'Import history from your media platforms.' : 'An administrator can link your account to your media profile.', 'people') : nothing}
          </div>
        </section>
      </div>
      <section class="card">
        <div class="card-header">
          <div>
            <h2>On repeat</h2>
            <div class="subtitle mt-1">The most popular titles in your community</div>
          </div>
          <a href="#library" class="button small">Explore library${icon('arrow')}</a>
        </div>
        <div class="card-body">
          ${
            d.topTitles.length
              ? html`<div class="poster-grid">
                  ${d.topTitles.map(
                    (m) =>
                      html`<button
                        class="text-left bg-transparent border-0 p-0"
                        @click=${() => this.controller.media.showMedia(m)}
                      >
                        <lens-poster title=${m.title} .src=${m.posterUrl ?? ''}></lens-poster>
                        <div class="media-title">${m.title}</div>
                        <div class="media-meta">
                          ${m.year ?? 'Year unknown'} ·
                          ${m.kind === 'movie' ? 'Movie' : 'TV series'}
                        </div>
                        <div class="media-play-count">
                          ${icon('play')}${number(m.recordedPlays)} recorded plays
                        </div>
                      </button>`,
                  )}
                </div>`
              : empty(
                  'Bring your library into focus',
                  'Add Plex or Jellyfin in Settings, then sync your library.',
                )
          }
        </div>
      </section>
      ${
        this.workspace.admin
          ? html`<div class="insight-banner">
              <span class="banner-icon">${icon('cleanup')}</span>
              <div>
                <h3 class="mb-1">A little breathing room for your library</h3>
                <div class="subtitle">
                  ${eligible.length ? `${number(eligible.length)} titles qualify for the default cleanup policy · ${size(eligible.reduce((s, x) => s + (x.item.estimatedBytes ?? 0), 0))} estimated space.` : 'Review quiet titles, protect favourites, and plan removals with your community.'}
                </div>
              </div>
              <a href="#cleanup" class="button">Review cleanup${icon('arrow')}</a>
            </div>`
          : nothing
      }
      ${
        this.workspace.admin && d.communities.length
          ? html`<section class="card mt-6">
              <div class="card-header">
                <h2>Community & invitations</h2>
                <span class="tag">Wizarr</span>
              </div>
              <div class="card-body flex gap-8 flex-wrap">
                ${d.communities.map(
                  (c) =>
                    html`<div>
                        <div class="muted text-xs">Wizarr members</div>
                        <div class="text-xl mt-2">${number(c.members)}</div>
                      </div>
                      <div>
                        <div class="muted text-xs">Accepted invitations</div>
                        <div class="text-xl mt-2">
                          ${number(c.acceptedInvitations)}
                          <span class="muted text-xs">of ${number(c.invitations)}</span>
                        </div>
                      </div>
                      <div>
                        <div class="muted text-xs">Pending invitations</div>
                        <div class="text-xl mt-2">${number(c.pendingInvitations)}</div>
                      </div>
                      <div>
                        <div class="muted text-xs">Expiring in 30 days</div>
                        <div class="text-xl mt-2">${number(c.expiringMembers)}</div>
                      </div>`,
                )}
              </div>
            </section>`
          : nothing
      }
      <div class="help-note">
        ${icon('info')}<span
          >Recorded plays combine qualified sessions and nonoverlapping native watch records.
          Qualified sessions require at least ${number(d.minimumPlaySeconds / 60)} minutes of active
          viewing. Provider counters remain separate. Enabled Plex runtime estimates assume full
          viewing and remain marked ≈ in every reporting period, including All recorded history.
          Enabled Jellyfin estimates use matched playback start/stop activity and appear with ≈ in
          every reporting period. They include pauses and are capped at runtime when known. Measured
          sessions take precedence over overlapping estimates. Plex-reported all-time totals stay
          separately labeled; they supply headline hours when no runtime estimate contributes from
          that server. Duration sources from the same server are never added twice. Missing history
          stays unknown.
          ${this.workspace.admin && d.unmatchedAccounts ? `${d.unmatchedAccounts} external accounts need a reviewed person link.` : ''}</span
        >
      </div>`;
  }
}
customElements.define('dashboard-page', DashboardPage);
