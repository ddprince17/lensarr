import type { FeatureController } from '../controllers/feature-controller';
import { LightDomElement } from './light-dom-element';

/** A feature view reads its controller; revisions propagate host/controller updates. */
export abstract class ControllerView<T extends FeatureController<object>> extends LightDomElement {
  static properties = { controller: { attribute: false }, revision: { type: Number } };
  controller!: T;
  revision = 0;

  protected get workspace() {
    return this.controller.workspace;
  }
}
