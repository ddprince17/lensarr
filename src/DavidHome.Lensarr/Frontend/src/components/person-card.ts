import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import type { Person } from '../models/person';
import { avatar } from '../templates/avatar';
import { personMetrics } from '../templates/person-metrics';
import { date, titleCase } from '../utils/formatting';

export class PersonCard extends ControllerView<PeopleController> {
  static properties = { ...ControllerView.properties, person: { attribute: false } };
  person: Person | null = null;

  render() {
    const p = this.person;
    if (!p) return nothing;
    return html`<article class="card person-card" aria-label=${p.name}>
      ${
        this.workspace.admin
          ? html`<label class="person-selection-control"
              ><input
                type="checkbox"
                aria-label=${`Select ${p.name}`}
                .checked=${this.controller.selected.has(p.id)}
                @change=${(e: Event) => this.controller.selectPerson(p, (e.target as HTMLInputElement).checked)}
              />
              Select</label
            >`
          : nothing
      }
      <div class="person-identity">
        ${avatar(p.name, p.avatarUrl)}
        <div class="person-name">
          <h2>${p.name}</h2>
          <div class="muted text-xs mt-1">
            ${p.email || (p.accounts.some((a) => a.isManaged) ? 'Managed profile' : 'No email reported')}
          </div>
        </div>
      </div>
      <div class="person-platforms" aria-label="Linked platforms">
        ${[...new Set(p.accounts.map((account) => account.provider))].map((provider) => html`<span class="tag">${titleCase(provider)}</span>`)}
      </div>
      ${personMetrics(p)}
      <div class="person-duration-note muted text-xs">
        ${p.watchTime?.estimatedPlays ? html`<span title="Watch time includes enabled estimates. View activity for calculation methods and missing durations.">≈ Includes estimated time</span>` : p.watchHours == null ? 'Watch time unavailable' : 'Known watch time'}
      </div>
      <dl class="person-favourites">
        <div>
          <dt>Favourite movie</dt>
          <dd>${p.favoriteMovie || 'Awaiting watch history'}</dd>
        </div>
        <div>
          <dt>Favourite series</dt>
          <dd>${p.favoriteSeries || 'Awaiting watch history'}</dd>
        </div>
      </dl>
      <div class="person-card-footer">
        <span class="muted text-xs">Last watched ${date(p.lastPlayedAt)}</span>
        <div class="person-actions">
          <button class="button small" @click=${() => void this.controller.showActivity(p)}>
            View activity
          </button>
          ${this.workspace.admin ? html`<button class="button small" @click=${() => void this.controller.managePerson(p)}>Manage profile</button>` : nothing}
        </div>
      </div>
    </article>`;
  }
}
customElements.define('person-card', PersonCard);
