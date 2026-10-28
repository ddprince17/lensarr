import '../components/listing-search';
import '../components/listing-pagination';
import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PreservationController } from '../controllers/preservation-controller';
import { listingEmpty } from '../templates/listing-empty';
import { heading } from '../templates/heading';
import { icon } from '../templates/icon';

import { date } from '../utils/formatting';
import { expressionText, ruleExpression } from '../utils/rule-expression';
import { protectionItemKeys } from '../models/protection';
export class PreservationPage extends ControllerView<PreservationController> {
  render() {
    return html`${heading('Keep what matters', 'Preserve individual titles or build rules from your library metadata.', html`<button class="button primary" ?disabled=${this.workspace.busy} @click=${() => this.workspace.run(() => this.controller.newProtection())}>${icon('plus')}Add preservation rule</button>`)}
      <div class="insight-banner mb-6 mt-0">
        <span class="banner-icon">${icon('shield')}</span>
        <div>
          <h3 class="mb-1">Favourites have a place here</h3>
          <div class="subtitle">
            Genres, ratings, tags, and collections can protect family films or other favourites. AI
            can suggest a rule for your review, using connected OpenAI or copy and paste.
          </div>
        </div>
      </div>
      <section class="card">
        <listing-search
          label="Search preservation rules"
          .listing=${this.controller.listing}
          .revision=${this.revision}
        ></listing-search>
        ${
          this.controller.listing.state.items.length
            ? html`<div class="table-wrap">
                <table class="preservation-table" aria-label="Preservation rules">
                  <thead>
                    <tr>
                      <th>Preservation rule</th>
                      <th>Conditions</th>
                      <th>Expires</th>
                      <th>Created by</th>
                      <th></th>
                    </tr>
                  </thead>
                  <tbody>
                    ${this.controller.listing.state.items.map(
                      (p) =>
                        html`<tr>
                          <td>
                            <div class="flex items-center gap-2">
                              ${icon('shield')}<strong class="font-medium">${p.name}</strong>
                            </div>
                            ${p.prompt ? html`<div class="muted text-xs mt-2 whitespace-normal max-w-sm">${p.prompt}</div>` : nothing}
                          </td>
                          <td>
                            ${
                              p.itemKey || p.itemKeys?.length
                                ? html`<span class="tag green"
                                    >${protectionItemKeys(p).length} individual
                                    title${protectionItemKeys(p).length === 1 ? '' : 's'}</span
                                  >`
                                : html`<p class="rule-table-expression">
                                    ${p.rule ? expressionText(ruleExpression(p.rule), this.controller.state.vocabulary) : 'No metadata conditions'}
                                  </p>`
                            }
                          </td>
                          <td>${p.expiresAt ? date(p.expiresAt) : 'Never'}</td>
                          <td>${p.createdBy}</td>
                          <td>
                            <div class="table-actions">
                              <button
                                class="button small"
                                @click=${() => this.workspace.run(() => this.controller.editProtection(p))}
                              >
                                Edit</button
                              ><button
                                class="button small"
                                @click=${() =>
                                  this.workspace.confirm(
                                    'Remove this preservation rule?',
                                    `“${p.name}” will stop excluding its matching titles from future cleanup checks.`,
                                    'REMOVE RULE',
                                    () => this.controller.removeProtection(p),
                                  )}
                              >
                                Remove
                              </button>
                            </div>
                          </td>
                        </tr>`,
                    )}
                  </tbody>
                </table>
              </div>`
            : listingEmpty(
                this.controller.listing,
                'Your favourites are worth keeping',
                'Add a title exception or a metadata rule before planning cleanup.',
                'shield',
              )
        }
        <listing-pagination
          label="Rules"
          .listing=${this.controller.listing}
          .revision=${this.revision}
        ></listing-pagination>
      </section>`;
  }
}
customElements.define('preservation-page', PreservationPage);
