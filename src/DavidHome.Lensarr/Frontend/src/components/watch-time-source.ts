import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { PersonActivitySource } from '../models/person-activity-source';
import { serverWatchTimeReference } from '../templates/server-watch-time-reference';
import { watchHours } from '../templates/watch-hours';
import { watchTimeSummary } from '../templates/watch-time-summary';
import { dateTime, number, titleCase } from '../utils/formatting';

/** One media server's contribution, shared by the overview and person details. */
export class WatchTimeSource extends LightDomElement {
  static properties = { source: { attribute: false } };
  source?: PersonActivitySource;

  render() {
    const source = this.source;
    if (!source) return nothing;
    const time = source.watchTime;
    const provider = titleCase(source.provider);
    const name = source.name || provider;
    return html`<section class="watch-source" aria-label=${name}>
      <div class="watch-source-heading">
        <div>
          <h3>${name}</h3>
          ${name.toLowerCase() !== provider.toLowerCase() ? html`<span class="field-help">${provider}</span>` : nothing}
        </div>
        <span class="tag ${source.needsAttention ? 'warning' : ''}">
          ${source.needsAttention ? 'Needs attention' : source.lastSuccessfulSync ? 'Imported' : 'Not synced yet'}
        </span>
      </div>
      <dl class="watch-source-metrics">
        <div>
          <dt>Watch hours</dt>
          <dd>${watchHours(time.hours, time, ' hrs')}</dd>
        </div>
        <div>
          <dt>Recorded plays</dt>
          <dd>${number(source.recordedPlays)}</dd>
        </div>
      </dl>
      ${watchTimeSummary(time)}
      <p class="field-help watch-source-origin">
        Imported playback history:
        ${source.evidenceProviders.length ? source.evidenceProviders.map(titleCase).join(', ') : 'No retained records in this period'}.
      </p>
      <div class="watch-source-explanations">
        <details class="watch-source-calculation">
          <summary>How hours are calculated</summary>
          <div>
            <p>${time.source}.</p>
            ${time.estimatedPlays - (time.activityEstimatedPlays ?? 0) > 0 ? html`<p>Runtime estimates assume full viewing for each retained watch record.</p>` : nothing}
            ${time.activityEstimatedPlays ? html`<p>Matched playback start/stop activity supplies ≈ ${number(time.activityEstimatedHours)} estimated hours from ${number(time.activityEstimatedPlays)} matched Jellyfin playback ${time.activityEstimatedPlays === 1 ? 'interval' : 'intervals'}. Elapsed time includes pauses and is capped at runtime when known. Incomplete or ambiguous pairs stay unknown.</p>` : nothing}
            ${time.missingDurationPlays ? html`<p>Records with unavailable duration still count as plays; no watch time is invented for them.</p>` : nothing}
            <p class="field-help">
              Last successful import: ${dateTime(source.lastSuccessfulSync)}.
            </p>
          </div>
        </details>
        ${serverWatchTimeReference(time)}
      </div>
    </section>`;
  }
}
customElements.define('watch-time-source', WatchTimeSource);
