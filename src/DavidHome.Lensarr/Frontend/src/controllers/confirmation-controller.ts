import type { ConfirmationState } from '../models/confirmation-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { FeatureController } from './feature-controller';

export class ConfirmationController extends FeatureController<ConfirmationState> {
  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      confirmation: '',
      confirmTitle: '',
      confirmDescription: '',
      required: '',
      confirmAction: null,
    });
  }
}
