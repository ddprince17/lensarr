import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { PersonActivitySource } from '../models/person-activity-source';
import type { WatchTime } from '../models/watch-time';
import { icon } from '../templates/icon';
import { watchTimeSummary } from '../templates/watch-time-summary';
import { number, titleCase } from '../utils/formatting';
import './watch-time-source';

/** Progressive disclosure keeps calculation detail out of the overview's main metrics. */
export class WatchTimeBreakdown extends LightDomElement {
  static properties = { time: { attribute: false }, sources: { attribute: false } };
  time?: WatchTime;
  sources: PersonActivitySource[] = [];

  render() {
    if (!this.time || this.sources.length === 0) return nothing;
    const providers = [...new Set(this.sources.map((source) => titleCase(source.provider)))].join(
      ', ',
    );
    return html`<details class="card watch-time-breakdown">
      <summary class="watch-time-breakdown-toggle">
        <span class="watch-time-breakdown-title">
          <strong>Watch time sources</strong>
          <span class="field-help"
            >${providers} · ${number(this.sources.length)}
            ${this.sources.length === 1 ? 'connection' : 'connections'}</span
          >
        </span>
        ${watchTimeSummary(this.time)}${icon('chevron')}
      </summary>
      <div class="watch-time-breakdown-body">
        <p class="field-help watch-time-explanation">
          Each connection contributes its imported watch-time data. Estimates are marked ≈.
          Overlapping records are counted once. A separate server dashboard total appears only when
          imported; its history or libraries can differ from this reporting period.
        </p>
        <div class="watch-source-grid">
          ${this.sources.map((source) => html`<watch-time-source .source=${source}></watch-time-source>`)}
        </div>
      </div>
    </details>`;
  }
}
customElements.define('watch-time-breakdown', WatchTimeBreakdown);
