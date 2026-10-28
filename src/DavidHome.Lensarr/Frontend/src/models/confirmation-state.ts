export interface ConfirmationState {
  confirmation: string;
  confirmTitle: string;
  confirmDescription: string;
  required: string;
  confirmAction: (() => Promise<void>) | null;
}
