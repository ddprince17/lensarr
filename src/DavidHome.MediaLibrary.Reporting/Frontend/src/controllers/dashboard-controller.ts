import type { Dashboard } from '../models/dashboard';
import type { DashboardState } from '../models/dashboard-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { MediaController } from './media-controller';
export class DashboardController extends FeatureController<DashboardState> {
  constructor(
    workspace: WorkspaceHost,
    readonly media: MediaController,
  ) {
    super(workspace, { dashboard: null });
  }
  async load() {
    this.state.dashboard = await api<Dashboard>(`/dashboard${this.workspace.period}`);
  }

  async syncLibrary(): Promise<void> {
    await api('/sync', 'POST');
    await this.workspace.poll();
  }
}
