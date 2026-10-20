import { html, nothing, type TemplateResult } from 'lit';
export function heading(
  title: string,
  description: string,
  actions: TemplateResult | typeof nothing = nothing,
) {
  return html`<div class="page-heading">
    <div>
      <h1>${title}</h1>
      <div class="subtitle">${description}</div>
    </div>
    <div class="flex items-center gap-3">${actions}</div>
  </div>`;
}
