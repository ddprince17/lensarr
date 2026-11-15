import { html, nothing } from 'lit';
import { WorkspaceView } from './workspace-view';
import { icon } from '../templates/icon';
import { dateTime } from '../utils/formatting';
import { syncProgress } from '../templates/sync-progress';

export class SyncActivity extends WorkspaceView {
  render() {
    const status = this.workspace.status;
    if (!this.workspace.admin || !status) return nothing;
    return html`<div class="sync-activity" role="status">
      ${status.syncRunning || status.syncQueued ? html`<span class="spinner sync-spinner"></span>` : icon(status.syncFailureCount ? 'info' : 'check')}
      <span
        >${
          status.syncRunning
            ? status.syncProgress
              ? html`${status.activeConnection ? html`${status.activeConnection}: ` : nothing}${syncProgress(status.syncProgress)}`
              : `Importing${status.activeConnection ? ` ${status.activeConnection}` : ' library data'}…`
            : status.syncQueued
              ? 'Import queued…'
              : status.syncFailureCount
                ? `${status.syncFailureCount} connection${status.syncFailureCount === 1 ? ' needs' : 's need'} attention`
                : status.lastSuccessfulSync
                  ? `Last successful import ${dateTime(status.lastSuccessfulSync)}`
                  : 'No imports completed yet'
        }</span
      >
      <a href="#sync">View sync status ${icon('arrow')}</a>
    </div>`;
  }
}
customElements.define('sync-activity', SyncActivity);
