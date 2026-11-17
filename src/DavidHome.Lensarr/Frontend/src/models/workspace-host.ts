import type { ReactiveControllerHost } from 'lit';
import type { ThemeController } from '../controllers/theme-controller';
import type { ModalName } from './modal-name';
import type { Session } from './session';
import type { WorkspaceStatus } from './workspace-status';

/** Shared application services; feature data remains in its owning controller. */
export interface WorkspaceHost extends ReactiveControllerHost {
  session: Session | null;
  readonly theme: ThemeController;
  readonly admin: boolean;
  readonly period: string;
  page: string;
  days: string;
  busy: boolean;
  error: string;
  mobileNav: boolean;
  modal: ModalName | null;
  status: WorkspaceStatus | null;
  route(): void;
  loadPage(): Promise<void>;
  poll(): Promise<void>;
  refreshSession(): Promise<void>;
  authenticate(data: FormData, setup: boolean): Promise<void>;
  logout(): Promise<void>;
  run(action: () => Promise<void>, message?: string): Promise<void>;
  notify(message: string): void;
  openModal(name: ModalName, returnFocus?: HTMLElement): Promise<void>;
  closeModal(): void;
  confirm(title: string, description: string, text: string, action: () => Promise<void>): void;
  changePeriod(days: string): void;
}
