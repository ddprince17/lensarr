import { LitElement } from 'lit';

/** Shares global Tailwind styles and waits for nested components before focus moves. */
export abstract class LightDomElement extends LitElement {
  protected override createRenderRoot(): HTMLElement {
    this.style.display = 'contents';
    return this;
  }

  protected override async getUpdateComplete(): Promise<boolean> {
    const result = await super.getUpdateComplete();
    const children = Array.from(this.querySelectorAll('*')).filter(
      (element): element is LitElement => element instanceof LitElement,
    );
    await Promise.all(children.map((element) => element.updateComplete));
    return result;
  }
}
