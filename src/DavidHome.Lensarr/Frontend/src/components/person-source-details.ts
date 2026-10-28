import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import './watch-time-source';

export class PersonSourceDetails extends ControllerView<PeopleController> {
  render() {
    const report = this.controller.state.activityReport;
    if (!report) return nothing;
    return html`<p class="field-help watch-time-explanation">
        Each connection contributes its imported watch-time data. Estimates are marked ≈.
        Overlapping records are counted once. A separate server dashboard total appears only when
        imported; its history or libraries can differ from this reporting period.
      </p>
      ${
        report.sources.length
          ? report.sources.map(
              (source) => html`<watch-time-source .source=${source}></watch-time-source>`,
            )
          : html`<p class="field-help">
              No enabled media-server connection is linked to this profile.
            </p>`
      }`;
  }
}
customElements.define('person-source-details', PersonSourceDetails);
