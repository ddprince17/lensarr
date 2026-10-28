import { html } from 'lit';
import { LightDomElement } from './light-dom-element';
import { ArtworkController } from '../controllers/artwork-controller';
export class LensPoster extends LightDomElement {
  static properties = {
    title: { type: String },
    src: { type: String },
    compact: { type: Boolean },
    index: { type: Number },
  };
  title = '';
  src = '';
  private readonly artwork = new ArtworkController(this, () => this.src, '.poster');
  compact = false;
  index = 0;
  render() {
    const hash = Array.from(this.title).reduce((s, c) => s + c.charCodeAt(0), 0);
    return html`<div
      class="poster ${this.compact ? 'poster-small' : ''} tone-${hash % 6}"
      aria-hidden="true"
    >
      ${
        this.artwork.url
          ? html`<img
              class="poster-image"
              src=${this.artwork.url}
              alt=""
              decoding="async"
              @error=${(event: Event) =>
                this.artwork.rejectImage((event.currentTarget as HTMLImageElement).src)}
            />`
          : html`<div class="poster-orbit"></div>
              <span class="poster-mark"
                >${this.title
                  .split(/[ :]+/)
                  .slice(0, 2)
                  .map((x) => x.charAt(0))
                  .join('')}</span
              >
              ${!this.compact ? html`<span class="poster-caption">${this.title}</span><span class="poster-line"></span>` : ''} `
      }
    </div>`;
  }
}
customElements.define('lens-poster', LensPoster);
