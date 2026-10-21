import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import { serverWatchTimeReference } from '../templates/server-watch-time-reference';
import { watchHours } from '../templates/watch-hours';
import { dateTime, number, titleCase } from '../utils/formatting';

export class PersonSourceDetails extends ControllerView<PeopleController> {
  render() {
    const report = this.controller.state.activityReport;
    if (!report) return nothing;
    return html`<p class="field-help">
        These contributions use the same selected history as the combined summary. Associated
        history providers enrich their media server; overlapping records are not added again.
      </p>
      ${
        report.sources.length
          ? report.sources.map(
              (source) =>
                html`<section class="person-source" aria-label=${source.name}>
                  <div class="person-source-heading">
                    <div>
                      <h3>${source.name || titleCase(source.provider)}</h3>
                      <span class="muted text-xs">${titleCase(source.provider)}</span>
                    </div>
                    <span class="tag ${source.needsAttention ? 'warning' : ''}"
                      >${source.needsAttention ? 'Needs attention' : source.lastSuccessfulSync ? 'Imported' : 'Not synced yet'}</span
                    >
                  </div>
                  <div class="person-source-summary">
                    <strong>${watchHours(source.watchTime.hours, source.watchTime, ' hrs')}</strong
                    ><span>${number(source.recordedPlays)} recorded plays</span>
                  </div>
                  <p class="field-help">${source.watchTime.source}</p>
                  ${source.watchTime.estimatedPlays ? html`<p class="field-help">${source.watchTime.knownHours != null ? `${number(source.watchTime.knownHours)} known hours + ` : ''}${number(source.watchTime.estimatedHours)} estimated hours.</p>` : nothing}
                  ${source.watchTime.activityEstimatedPlays ? html`<p class="field-help">Matched playback start/stop activity supplies ${number(source.watchTime.activityEstimatedHours)} estimated hours. Elapsed time includes pauses and is capped at runtime when known.</p>` : nothing}
                  ${source.watchTime.estimatedPlays - (source.watchTime.activityEstimatedPlays ?? 0) > 0 ? html`<p class="field-help">Runtime estimates assume full viewing for each retained watch record.</p>` : nothing}
                  ${source.watchTime.missingDurationPlays ? html`<p class="field-help">${number(source.watchTime.missingDurationPlays)} playback records have no available duration.</p>` : nothing}
                  <div class="field-help">
                    History from
                    ${source.evidenceProviders.length ? source.evidenceProviders.map(titleCase).join(', ') : 'no retained playback records'}.
                    Last successful import: ${dateTime(source.lastSuccessfulSync)}.
                  </div>
                  ${serverWatchTimeReference(source.watchTime)}
                </section>`,
            )
          : html`<p class="field-help">
              No enabled media-server connection is linked to this profile.
            </p>`
      }`;
  }
}
customElements.define('person-source-details', PersonSourceDetails);
