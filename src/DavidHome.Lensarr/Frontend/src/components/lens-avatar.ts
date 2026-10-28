import { html } from 'lit';
import { LightDomElement } from './light-dom-element';
import { ArtworkController } from '../controllers/artwork-controller';

export class LensAvatar extends LightDomElement {
  static properties = {
    name: { type: String },
    src: { type: String },
  };
  name = '';
  src = '';
  private readonly artwork = new ArtworkController(this, () => this.src, '.avatar');

  render() {
    return html`<span class="avatar" aria-hidden="true">
      ${
        this.artwork.url
          ? html`<img
              src=${this.artwork.url}
              alt=""
              decoding="async"
              @error=${(event: Event) =>
                this.artwork.rejectImage((event.currentTarget as HTMLImageElement).src)}
            />`
          : this.name
              .split(' ')
              .filter(Boolean)
              .slice(0, 2)
              .map((word) => word[0])
              .join('')
      }
    </span>`;
  }
}
customElements.define('lens-avatar', LensAvatar);
