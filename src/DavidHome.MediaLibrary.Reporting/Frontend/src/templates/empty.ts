import { html } from 'lit';
import { icon } from './icon';
export function empty(title: string, description: string, symbol = 'library') {
  return html`<div class="empty">${icon(symbol)}<strong>${title}</strong>${description}</div>`;
}
