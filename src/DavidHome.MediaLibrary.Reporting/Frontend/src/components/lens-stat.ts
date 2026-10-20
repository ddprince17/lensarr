import { html } from 'lit';
import { icon } from '../templates/icon';
import { LightDomElement } from './light-dom-element';
export class LensStat extends LightDomElement {
  static properties = {
    label: { type: String },
    value: { type: String },
    detail: { type: String },
    symbol: { type: String },
    accent: { type: Boolean },
  };
  label = '';
  value = '';
  detail = '';
  symbol = 'play';
  accent = false;
  render() {
    return html`<article class="stat-card ${this.accent ? 'stat-accent' : ''}">
      <div class="flex items-center justify-between">
        <span class="muted text-sm">${this.label}</span
        ><span class="stat-icon">${icon(this.symbol)}</span>
      </div>
      <div class="stat-value">${this.value}</div>
      <div class="text-xs muted">${this.detail}</div>
    </article>`;
  }
}
customElements.define('lens-stat', LensStat);
