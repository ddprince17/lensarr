import { html, nothing, type PropertyValues } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { SyncRun } from '../models/sync-run';
import { icon } from '../templates/icon';
import { syncStage } from '../templates/sync-outcome';
import { uid } from '../utils/uid';

/** Optional administrator diagnostics stay beside the recovery guidance. */
export class SyncTechnicalDetails extends LightDomElement {
  static properties = {
    run: { attribute: false },
    expanded: { state: true },
    copyStatus: { state: true },
  };
  run!: SyncRun;
  private expanded = false;
  private copyStatus = '';
  private copyEpoch = 0;
  private readonly panelId = `sync-technical-${uid()}`;

  override willUpdate(changed: PropertyValues): void {
    if (changed.has('run') && (changed.get('run') as SyncRun | undefined)?.id !== this.run.id) {
      this.expanded = false;
      this.copyStatus = '';
      ++this.copyEpoch;
    }
  }

  override disconnectedCallback(): void {
    ++this.copyEpoch;
    super.disconnectedCallback();
  }

  private get transcript(): string {
    const run = this.run;
    return [
      `Import ID: ${run.id}`,
      `Connection: ${run.connectionName} (${run.kind})`,
      `Stage: ${syncStage(run.stage)}`,
      `Failure category: ${run.errorCode ?? 'unavailable'}`,
      `Started: ${run.startedAt ?? 'Not started'}`,
      `Finished: ${run.finishedAt ?? 'Not finished'}`,
      '',
      run.technicalDetails ?? 'Exception details were not recorded for this import.',
    ].join('\n');
  }

  private async copy(): Promise<void> {
    const epoch = ++this.copyEpoch;
    try {
      await navigator.clipboard.writeText(this.transcript);
      if (epoch === this.copyEpoch) this.copyStatus = 'Details copied.';
    } catch {
      if (epoch !== this.copyEpoch) return;
      this.copyStatus = 'Copy is unavailable. Select the details below and copy them.';
      const transcript = this.querySelector('pre');
      if (transcript) {
        const range = document.createRange();
        range.selectNodeContents(transcript);
        const selection = window.getSelection();
        selection?.removeAllRanges();
        selection?.addRange(range);
        transcript.focus();
      }
    }
  }

  render() {
    return html`<div class="sync-technical">
      <button
        type="button"
        class="button small sync-technical-toggle"
        aria-expanded=${this.expanded}
        aria-controls=${this.panelId}
        @click=${() => {
          this.expanded = !this.expanded;
          this.copyStatus = '';
          ++this.copyEpoch;
        }}
      >
        ${icon('log')}Technical details${icon('chevron', this.expanded ? 'expanded' : '')}
      </button>
      ${
        this.expanded
          ? html`<section
              id=${this.panelId}
              class="sync-technical-panel"
              aria-label="Technical details"
            >
              <div class="sync-technical-toolbar">
                <p class="field-help">
                  Exception details and import ID for troubleshooting. Credentials are redacted.
                </p>
                <button type="button" class="button small" @click=${() => void this.copy()}>
                  Copy details
                </button>
              </div>
              ${!this.run.technicalDetails ? html`<p class="notice mt-3">Exception details were not recorded for this import. Retry the connection after updating to capture the cause.</p>` : nothing}
              <pre tabindex="0" aria-label="Technical diagnostic transcript">
${this.transcript}</pre>
              <p class="field-help" role="status" aria-live="polite">${this.copyStatus}</p>
            </section>`
          : nothing
      }
    </div>`;
  }
}
customElements.define('sync-technical-details', SyncTechnicalDetails);
