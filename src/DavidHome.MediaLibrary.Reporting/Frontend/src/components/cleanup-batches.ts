import { html, nothing } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { CleanupController } from '../controllers/cleanup-controller';
import { badge } from '../templates/badge';
import { empty } from '../templates/empty';
import { icon } from '../templates/icon';

import { date, size } from '../utils/formatting';
export class CleanupBatches extends ControllerView<CleanupController> {
  render() {
    if (!this.controller.state.batches.length)
      return html`<section class="card">
        ${empty('No cleanup plans yet', 'Select eligible titles to create your first reviewed draft.', 'cleanup')}
      </section>`;
    return html`${this.controller.state.batches.map(
      (b) =>
        html`<section class="card batch-card">
          <div class="flex justify-between items-start gap-4 flex-wrap">
            <div>
              <div class="flex items-center gap-3">
                <h2>${b.name}</h2>
                ${badge(b.status)}
              </div>
              <div class="muted text-xs mt-2">
                Created ${date(b.createdAt)} · ${b.targets.length} titles ·
                ${size(b.targets.reduce((s, t) => s + (t.estimatedBytes ?? 0), 0))}
              </div>
              <div class="muted text-xs mt-2">
                ${b.noticesCompletedAt ? `Notices confirmed ${date(b.noticesCompletedAt)}` : 'Notices awaiting confirmation'}${b.deleteAfter ? ` · Earliest deletion ${date(b.deleteAfter)}` : ''}
              </div>
            </div>
            <div class="flex gap-2 flex-wrap">
              ${
                b.status === 'draft'
                  ? html`<button
                      class="button primary"
                      @click=${() =>
                        this.workspace.confirm(
                          'Approve this deletion plan?',
                          'This approves the exact titles below for permanent file deletion after notices and the waiting period. Conditions are checked again before execution.',
                          'APPROVE DELETION',
                          () => this.controller.approveBatch(b),
                        )}
                    >
                      Approve plan
                    </button>`
                  : nothing
              }
              ${
                b.status === 'approved'
                  ? html`<button
                        class="button"
                        @click=${() => {
                          this.controller.reports.state.selectedBatch = b.id;
                          location.hash = 'reports';
                        }}
                      >
                        Review notices</button
                      >${
                        !b.noticesCompletedAt
                          ? html`<button
                              class="button"
                              @click=${() =>
                                this.workspace.confirm(
                                  'Confirm that notices were sent',
                                  'Confirm this only after the approved plan was communicated to the affected users, using exported notices or another channel. The waiting period starts now.',
                                  'NOTICES SENT',
                                  () => this.controller.confirmNotices(b),
                                )}
                            >
                              Confirm external notices
                            </button>`
                          : html`<button
                              class="button danger"
                              ?disabled=${!b.deleteAfter || new Date(b.deleteAfter).getTime() > Date.now()}
                              @click=${() =>
                                this.workspace.confirm(
                                  this.workspace.session!.demo
                                    ? 'Simulate this deletion?'
                                    : 'Permanently delete these media files?',
                                  'The app refreshes usage, checks active playback, and verifies that the reviewed files still match. A provider deletion permanently removes the files it manages.',
                                  'DELETE MEDIA',
                                  () => this.controller.executeBatch(b),
                                )}
                            >
                              ${icon('cleanup')}${this.workspace.session!.demo ? 'Simulate deletion' : 'Execute deletion'}
                            </button>`
                      }`
                  : nothing
              }
              ${
                ['draft', 'approved'].includes(b.status)
                  ? html`<button
                      class="button small"
                      @click=${() =>
                        this.workspace.run(
                          () => this.controller.cancelBatch(b),
                          'Batch cancelled.',
                        )}
                    >
                      Cancel plan
                    </button>`
                  : nothing
              }
            </div>
          </div>
          <details class="batch-targets">
            <summary class="text-xs cursor-pointer">
              Review ${b.targets.length} planned titles
            </summary>
            ${b.targets.map(
              (t) =>
                html`<div class="batch-target">
                  <div>${t.title}<small>${t.result || t.reason}</small></div>
                  <div class="flex items-center gap-3 flex-wrap">
                    <span class="muted">${size(t.estimatedBytes)}</span
                    >${badge(t.status)}${t.status === 'uncertain' ? html`<button class="button small" @click=${() => this.controller.resolveOutcome(b.id, t.itemKey, true)}>Verified removed</button><button class="button small" @click=${() => this.controller.resolveOutcome(b.id, t.itemKey, false)}>Verified retained</button>` : nothing}
                  </div>
                </div>`,
            )}
          </details>
        </section>`,
    )}`;
  }
}
customElements.define('cleanup-batches', CleanupBatches);
