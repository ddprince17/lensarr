import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { empty } from '../templates/empty';
import { heading } from '../templates/heading';
import { periodPicker } from '../templates/period-picker';
import { number } from '../utils/formatting';
import '../components/people-toolbar';
import '../components/person-card';

export class PeoplePage extends ControllerView<PeopleController> {
  render() {
    const s = this.controller.state;
    const pages = Math.max(1, Math.ceil(s.total / s.pageSize));
    return html`${heading(this.workspace.admin ? 'The people behind the plays' : 'Your viewing story', 'Watch time, favourite titles, and activity across linked platforms.', periodPicker(this.workspace))}
      <people-toolbar .controller=${this.controller} .revision=${this.revision}></people-toolbar>
      ${s.error ? html`<div class="error" role="alert">${s.error}<button class="button small ml-3" @click=${() => void this.controller.loadResults()}>Retry people</button></div>` : nothing}
      <section class="people-results" aria-label="People" aria-busy=${s.loading}>
        ${
          s.loading
            ? html`<div class="people-loading" role="status">
                <span class="spinner sync-spinner"></span>Loading people…
              </div>`
            : s.results.length
              ? html`<div class="people-grid">
                  ${s.results.map((person) => html`<person-card .person=${person} .controller=${this.controller} .revision=${this.revision}></person-card>`)}
                </div>`
              : html`<div class="card">
                  ${empty(s.totalPeople ? 'No matching people' : 'No linked people yet', s.totalPeople ? 'Try another name, platform or activity filter.' : this.workspace.admin ? 'Import your media-server users, then review links between their platform accounts.' : 'Ask an administrator to link your platform profile.', 'people')}
                </div>`
        }
      </section>
      <nav class="people-pagination" aria-label="People pages">
        <div class="muted text-xs" role="status">
          ${s.total ? `${number((s.page - 1) * s.pageSize + 1)}–${number(Math.min(s.page * s.pageSize, s.total))} of ${number(s.total)} people` : 'No people to display'}
        </div>
        <div class="people-page-controls">
          <label class="muted text-xs" for="people-page-size">Per page</label>
          <select
            id="people-page-size"
            .value=${String(s.pageSize)}
            @change=${(e: Event) => this.controller.filterPeople('pageSize', (e.target as HTMLSelectElement).value)}
          >
            <option value="12">12</option>
            <option value="24">24</option>
            <option value="48">48</option>
          </select>
          <span class="muted text-xs">Page ${s.page} of ${pages}</span>
          <button
            class="button small"
            ?disabled=${s.page <= 1 || s.loading}
            @click=${() => this.controller.changePage(-1)}
          >
            Previous
          </button>
          <button
            class="button small"
            ?disabled=${s.page >= pages || s.loading}
            @click=${() => this.controller.changePage(1)}
          >
            Next
          </button>
        </div>
      </nav>
      <p class="field-help">
        Each profile combines linked accounts using the selected period. Estimated hours are marked
        ≈. View activity for recent watches, source details, and server-reported reference totals.
      </p>`;
  }
}
customElements.define('people-page', PeoplePage);
