import type { WorkspaceHost } from '../models/workspace-host';
import { LightDomElement } from './light-dom-element';

/** A shell view receives only application-level session and navigation services. */
export abstract class WorkspaceView extends LightDomElement {
  static properties = { workspace: { attribute: false }, revision: { type: Number } };
  workspace!: WorkspaceHost;
  revision = 0;
}
