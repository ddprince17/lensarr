import { html } from 'lit';
import { ControllerView } from '../components/controller-view';
import type { PeopleController } from '../controllers/people-controller';

export class PeopleBulkForm extends ControllerView<PeopleController> {
  render() {
    const c = this.controller;
    const choice = (
      label: string,
      value: string,
      update: (value: string) => void,
      access = false,
    ) =>
      html` <label
        >${label}<select
          aria-label=${label}
          .value=${value}
          @change=${(e: Event) => {
            update((e.target as HTMLSelectElement).value);
            this.workspace.requestUpdate();
          }}
        >
          <option value="">Leave unchanged</option>
          ${
            access
              ? html`<option value="useSyncedAccess">Use synced access</option>
                  <option value="noLibraries">No libraries</option>`
              : html`<option value="true">Enable</option>
                  <option value="false">Disable</option>`
          }
        </select></label
      >`;
    return html`<form
      @submit=${(e: Event) => {
        e.preventDefault();
        void (async () => {
          let succeeded = false;
          await this.workspace.run(async () => {
            await c.applyBulk();
            succeeded = true;
          });
          if (succeeded) {
            this.workspace.closeModal();
            c.clearSelection();
            await this.updateComplete;
            document
              .querySelector<HTMLInputElement>('[aria-label="Select people on this page"]')
              ?.focus();
          }
        })();
      }}
    >
      <p>${c.selected.size} selected: ${[...c.selected.values()].join(', ')}</p>
      ${choice(
        'Library access',
        c.bulkAccess,
        (v) => {
          c.bulkAccess = v === 'useSyncedAccess' || v === 'noLibraries' ? v : '';
        },
        true,
      )}
      ${choice('Include this person in removal notices', c.bulkNotices, (v) => (c.bulkNotices = v))}
      <p>
        Review:
        ${c.bulkAccess ? `Library access: ${c.bulkAccess === 'useSyncedAccess' ? 'use synced access' : 'no libraries'}. ` : ''}${c.bulkNotices ? `Removal notices ${c.bulkNotices === 'true' ? 'enabled' : 'disabled'}.` : ''}
      </p>
      <button
        class="button primary"
        ?disabled=${this.workspace.busy || (!c.bulkAccess && !c.bulkNotices) || c.selected.size > 200}
      >
        Apply changes
      </button>
      ${c.selected.size > 200 ? html`<p>Select at most 200 people.</p>` : ''}
    </form>`;
  }
}
customElements.define('people-bulk-form', PeopleBulkForm);
