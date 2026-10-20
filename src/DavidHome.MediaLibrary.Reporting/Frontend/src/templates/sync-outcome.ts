import { html, nothing } from 'lit';
import type { SyncRun } from '../models/sync-run';
import { titleCase } from '../utils/formatting';

export const syncOutcome = (status: SyncRun['status']) =>
  html`<span
    class="tag ${status === 'succeeded' ? 'green' : ['failed', 'interrupted'].includes(status) ? 'red' : 'amber'}"
  >
    ${status === 'running' ? html`<span class="spinner sync-spinner"></span>` : nothing}
    ${status === 'running' ? 'Importing' : titleCase(status)}
  </span>`;

export const syncStage = (stage: SyncRun['stage']): string =>
  ({
    queued: 'Waiting to start',
    reading: 'Reading provider data',
    preparing: 'Preparing imported records',
    artwork: 'Refreshing cached artwork',
    saving: 'Saving imported records',
    completed: 'Import complete',
  })[stage];
