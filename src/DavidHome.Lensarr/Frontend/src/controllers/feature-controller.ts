import type { ReactiveController } from 'lit';
import type { WorkspaceHost } from '../models/workspace-host';

/** Keeps a feature's state across navigation and notifies the Lit host when it changes. */
export abstract class FeatureController<TState extends object> implements ReactiveController {
  readonly state: TState;

  constructor(
    readonly workspace: WorkspaceHost,
    initial: TState,
  ) {
    this.state = new Proxy(initial, {
      set: (target, property, value) => {
        const changed = !Object.is(Reflect.get(target, property), value);
        const applied = Reflect.set(target, property, value);
        if (applied && changed) this.workspace.requestUpdate();
        return applied;
      },
    });
    workspace.addController(this);
  }

  hostDisconnected(): void {}
}
