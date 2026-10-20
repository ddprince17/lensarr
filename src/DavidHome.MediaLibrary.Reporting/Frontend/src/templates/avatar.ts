import { html } from 'lit';
export function avatar(name: string, src?: string | null) {
  return html`<lens-avatar .name=${name} .src=${src ?? ''}></lens-avatar>`;
}
