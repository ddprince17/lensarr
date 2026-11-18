import { html, nothing } from 'lit';
import { keyed } from 'lit/directives/keyed.js';
import { CleanupController } from '../controllers/cleanup-controller';
import { ConfirmationController } from '../controllers/confirmation-controller';
import { DashboardController } from '../controllers/dashboard-controller';
import { LibraryController } from '../controllers/library-controller';
import { MediaController } from '../controllers/media-controller';
import { PeopleController } from '../controllers/people-controller';
import { PreservationController } from '../controllers/preservation-controller';
import { ReportsController } from '../controllers/reports-controller';
import { SettingsController } from '../controllers/settings-controller';
import { ThemeController } from '../controllers/theme-controller';
import { SynchronizationController } from '../controllers/synchronization-controller';
import { StartupController } from '../controllers/startup-controller';
import type { ModalName } from '../models/modal-name';
import { navigation } from '../models/navigation';
import type { Session } from '../models/session';
import type { WorkspaceHost } from '../models/workspace-host';
import type { WorkspaceStatus } from '../models/workspace-status';
import type { KeepDecisionEdit } from '../models/keep-decision-edit';
import type { KeepBulkDecisionEdit } from '../models/keep-bulk-decision-edit';
import { WorkspaceService } from '../services/workspace-service';
import { requesterPerson } from '../services/requester-person';
import { LightDomElement } from './light-dom-element';
import './register-elements';
import './startup-status';

/** Application shell: session, routing, operation feedback and dialog focus. */
export class LensarrApp extends LightDomElement implements WorkspaceHost {
  static properties = Object.fromEntries(
    [
      'session',
      'page',
      'loading',
      'busy',
      'error',
      'toast',
      'mobileNav',
      'days',
      'modal',
      'keepDecisionEdit',
      'keepBulkDecisionEdit',
      'status',
    ].map((key) => [key, { state: true }]),
  );
  session: Session | null = null;
  page = 'dashboard';
  loading = true;
  busy = false;
  error = '';
  toast = '';
  mobileNav = false;
  days = '30';
  modal: ModalName | null = null;
  private keepDecisionEdit: KeepDecisionEdit | null = null;
  private keepBulkDecisionEdit: KeepBulkDecisionEdit | null = null;
  status: WorkspaceStatus | null = null;
  readonly theme = new ThemeController(this);
  private readonly workspaceService = new WorkspaceService();
  readonly startup = new StartupController(
    () => this.requestUpdate(),
    (signal) => this.refreshSession(signal),
    (first, signal) => this.resumeStartup(first, signal),
  );
  private readonly people = new PeopleController(this);
  private readonly preservation = new PreservationController(this);
  private readonly media = new MediaController(this, this.preservation);
  private readonly reports = new ReportsController(this, this.people);
  private readonly cleanup = new CleanupController(this, this.people, this.reports, this.media);
  private readonly dashboard = new DashboardController(this, this.media);
  private readonly library = new LibraryController(this, this.media, this.preservation);
  private readonly settings = new SettingsController(this, this.people);
  private readonly synchronization = new SynchronizationController(this);
  private readonly confirmation = new ConfirmationController(this);
  private timer?: number;
  private toastTimer?: number;
  private epoch = 0;
  private revision = 0;
  private modalEpoch = 0;
  private lastFocus: HTMLElement | null = null;

  get admin(): boolean {
    return this.session?.role === 'admin';
  }
  get period(): string {
    return this.days ? `?days=${this.days}` : '';
  }

  protected override createRenderRoot(): HTMLElement {
    this.replaceChildren();
    return super.createRenderRoot();
  }

  readonly route = (): void => {
    ++this.modalEpoch;
    const requested = location.hash.slice(1).split('?')[0] || 'dashboard';
    this.page = navigation.some((item) => item.id === requested && (!item.admin || this.admin))
      ? requested
      : 'dashboard';
    if (this.page !== 'reports') this.reports.deliveryListing.cancel();
    this.mobileNav = false;
    this.error = '';
    this.modal = null;
    this.keepDecisionEdit = null;
    this.keepBulkDecisionEdit = null;
    if (this.startup.state?.ready && this.session?.authenticated) void this.loadPage();
  };

  private readonly expired = (): void => {
    if (this.session?.authenticated) {
      this.session = { ...this.session, authenticated: false };
      this.modal = null;
      this.keepDecisionEdit = null;
      this.keepBulkDecisionEdit = null;
      this.people.clearSelection();
      this.error = 'Your session expired. Sign in again.';
    }
  };

  private readonly keydown = (event: KeyboardEvent): void => {
    if (event.key === 'Escape') {
      this.closeModal();
      this.mobileNav = false;
    }
    if (event.key === 'Tab' && this.modal) {
      const dialog = this.querySelector('[role=dialog]');
      const focusable = Array.from(
        dialog?.querySelectorAll<HTMLElement>(
          'button:not(:disabled), input:not(:disabled), select, textarea, a[href], summary',
        ) || [],
      ).filter((element) => element.tabIndex >= 0);
      if (focusable.length && event.shiftKey && document.activeElement === focusable[0]) {
        event.preventDefault();
        focusable.at(-1)?.focus();
      } else if (
        focusable.length &&
        !event.shiftKey &&
        document.activeElement === focusable.at(-1)
      ) {
        event.preventDefault();
        focusable[0]?.focus();
      }
    }
  };

  override connectedCallback(): void {
    super.connectedCallback();
    window.addEventListener('hashchange', this.route);
    window.addEventListener('session-expired', this.expired);
    window.addEventListener('keydown', this.keydown);
    window.addEventListener('application-preparing', this.preparing);
    this.addEventListener('keep-decision-edit', this.keepDecisionRequested);
    this.addEventListener('keep-bulk-decision', this.keepBulkDecisionRequested);
    void this.initialize();
    this.timer = window.setInterval(() => {
      if (this.startup.state?.ready && this.session?.authenticated && !this.modal && !this.busy)
        void this.poll();
    }, 5000);
  }

  override disconnectedCallback(): void {
    ++this.modalEpoch;
    super.disconnectedCallback();
    clearInterval(this.timer);
    clearTimeout(this.toastTimer);
    window.removeEventListener('hashchange', this.route);
    window.removeEventListener('session-expired', this.expired);
    window.removeEventListener('keydown', this.keydown);
    window.removeEventListener('application-preparing', this.preparing);
    this.removeEventListener('keep-decision-edit', this.keepDecisionRequested);
    this.removeEventListener('keep-bulk-decision', this.keepBulkDecisionRequested);
    this.startup.disconnect();
  }

  private async initialize(): Promise<void> {
    this.startup.connect();
  }

  private readonly preparing = (): void => this.startup.preparing();

  private async resumeStartup(first: boolean, signal: AbortSignal): Promise<void> {
    try {
      await this.refreshSession(signal);
      if (signal.aborted || !this.isConnected) return;
      if (this.session?.authenticated) {
        if (first) this.route();
        await this.poll();
      }
    } catch (error) {
      this.error = (error as Error).message;
      throw error;
    } finally {
      if (!this.session?.authenticated) this.loading = false;
    }
  }

  async refreshSession(signal?: AbortSignal): Promise<void> {
    this.session = await this.workspaceService.refreshSession(signal);
  }

  async authenticate(data: FormData, setup: boolean): Promise<void> {
    this.session = await this.workspaceService.authenticate(data, setup);
    if (this.startup.state?.ready) this.route();
  }

  async logout(): Promise<void> {
    this.session = await this.workspaceService.logout();
    this.people.clearSelection();
    this.modal = null;
    this.keepDecisionEdit = null;
  }

  async poll(): Promise<void> {
    if (!this.startup.state?.ready) return;
    try {
      const previousStatus = this.status;
      const previousSync = this.status?.lastSuccessfulSync;
      this.status = await this.workspaceService.readStatus();
      if (
        this.page === 'people' &&
        this.admin &&
        previousSync !== this.status.lastSuccessfulSync &&
        this.people.duplicates.state.open &&
        !this.people.duplicates.listing.state.loading
      ) {
        void this.people.duplicates.load();
      }
      if (this.page === 'sync' && !this.synchronization.listing.state.loading) {
        await this.synchronization.load();
      }
      if (
        this.page === 'settings' &&
        this.settings.state.tab === 'connections' &&
        !this.modal &&
        (this.status.syncRunning ||
          this.status.syncQueued ||
          previousStatus?.syncRunning ||
          previousStatus?.syncQueued ||
          previousSync !== this.status.lastSuccessfulSync ||
          previousStatus?.syncFailureCount !== this.status.syncFailureCount)
      ) {
        await this.settings.loadConnections();
      }
      if (
        this.page === 'cleanup' &&
        (this.status?.running || ['batches', 'history'].includes(this.cleanup.state.tab))
      ) {
        await this.cleanup.refreshBatches();
      }
      if (this.page === 'reports' && this.admin) {
        await this.reports.refreshActiveBatches();
        await this.reports.refreshDeliveries();
      }
    } catch (error) {
      if (this.session?.authenticated) this.error = (error as Error).message;
    }
  }

  async loadPage(): Promise<void> {
    if (!this.startup.state?.ready) return;
    const epoch = ++this.epoch;
    this.loading = true;
    this.error = '';
    try {
      switch (this.page) {
        case 'dashboard':
          await this.dashboard.load();
          break;
        case 'library':
          await import('../pages/library-page');
          await this.library.load();
          break;
        case 'people':
          await this.people.load();
          break;
        case 'cleanup':
          await import('../pages/cleanup-workspace');
          await this.cleanup.load();
          break;
        case 'exceptions':
          await this.preservation.load();
          break;
        case 'reports':
          await import('../pages/reports-page');
          if (epoch !== this.epoch) break;
          await this.reports.load();
          break;
        case 'settings':
          await this.settings.load();
          break;
        case 'sync':
          await import('../pages/synchronization-page');
          await this.synchronization.load();
          break;
      }
    } catch (error) {
      if (epoch === this.epoch) this.error = (error as Error).message;
    } finally {
      if (epoch === this.epoch) this.loading = false;
    }
  }

  changePeriod(days: string): void {
    this.days = days;
    this.library.listing.reset();
    this.people.listing.reset();
    void this.loadPage();
  }

  async run(action: () => Promise<void>, message?: string): Promise<void> {
    if (this.busy) return;
    this.busy = true;
    this.error = '';
    try {
      await action();
      if (message) this.notify(message);
    } catch (error) {
      this.error = (error as Error).message;
    } finally {
      this.busy = false;
      if (this.modal) {
        await this.updateComplete;
        const dialog = this.querySelector('[role=dialog]');
        if (dialog && !dialog.contains(document.activeElement)) {
          dialog
            .querySelector<HTMLElement>('button:not(:disabled), input:not(:disabled), select')
            ?.focus();
        }
      }
    }
  }

  notify(message: string): void {
    this.toast = message;
    clearTimeout(this.toastTimer);
    this.toastTimer = window.setTimeout(() => {
      this.toast = '';
    }, 4500);
  }

  async openModal(name: ModalName, returnFocus?: HTMLElement): Promise<void> {
    const epoch = ++this.modalEpoch;
    const trigger = returnFocus ?? (document.activeElement as HTMLElement | null);
    if (name === 'media') await import('../dialogs/media-detail');
    if (name === 'person') await import('../dialogs/person-form');
    if (name === 'recipientReview') await import('../dialogs/notice-recipient-review');
    if (name === 'keepDecision') await import('../dialogs/keep-decision-form');
    if (name === 'keepBulkDecision') await import('../dialogs/keep-bulk-decision-form');
    if (name === 'cleanupNotices') await import('../dialogs/cleanup-notice-plan');
    if (name === 'cleanupReview') await import('../dialogs/cleanup-execution-review');
    if (name === 'cleanupCancel') await import('../dialogs/cleanup-cancel');
    if (epoch !== this.modalEpoch || !this.session?.authenticated) return;
    this.lastFocus = trigger;
    this.modal = name;
    this.error = '';
    await this.updateComplete;
    const initialFocus =
      this.querySelector<HTMLElement>('[role=dialog] [data-modal-focus]') ??
      this.querySelector<HTMLElement>(
        '[role=dialog] input, [role=dialog] select, [role=dialog] button',
      );
    initialFocus?.focus();
  }

  closeModal(): void {
    if (this.busy && this.modal !== 'media' && this.modal !== 'personActivity') return;
    const closing = this.modal;
    ++this.modalEpoch;
    this.modal = null;
    if (closing === 'keepDecision') this.keepDecisionEdit = null;
    if (closing === 'keepBulkDecision') this.keepBulkDecisionEdit = null;
    this.error = '';
    this.lastFocus?.focus();
  }

  private readonly keepDecisionRequested = (event: Event): void => {
    const detail = (event as CustomEvent<KeepDecisionEdit>).detail;
    this.keepDecisionEdit = detail;
    void this.openModal('keepDecision', detail.returnFocus);
  };

  private readonly keepBulkDecisionRequested = (event: Event): void => {
    const detail = (event as CustomEvent<KeepBulkDecisionEdit>).detail;
    this.keepBulkDecisionEdit = detail;
    void this.openModal('keepBulkDecision', detail.returnFocus);
  };

  confirm(title: string, description: string, text: string, action: () => Promise<void>): void {
    Object.assign(this.confirmation.state, {
      confirmTitle: title,
      confirmDescription: description,
      confirmation: '',
      required: text,
      confirmAction: action,
    });
    void this.openModal('confirmation');
  }

  override render() {
    const revision = ++this.revision;
    if (!this.startup.state?.identityReady || !this.session)
      return html`<startup-status
        .controller=${this.startup}
        .revision=${revision}
      ></startup-status>`;
    if (!this.session.authenticated)
      return html`<auth-page
        .workspace=${this}
        .revision=${revision}
        .startup=${this.startup}
      ></auth-page>`;
    if (!this.startup.state.ready)
      return html`<startup-status
        .controller=${this.startup}
        .revision=${revision}
      ></startup-status>`;
    return html`<div class="shell">
        <lens-sidebar .workspace=${this} .revision=${revision}></lens-sidebar>
        <main class="main">
          <lens-topbar .workspace=${this} .revision=${revision}></lens-topbar>
          <sync-activity .workspace=${this} .revision=${revision}></sync-activity>
          <div class="workspace">
            ${this.error && !this.modal ? html`<div class="error" role="alert">${this.error}<button class="button small ml-3" @click=${() => this.loadPage()}>Reload page</button></div>` : nothing}
            ${this.status?.error && !this.error ? html`<div class="notice">${this.status.error}</div>` : nothing}
            ${
              this.admin && this.status?.cleanupCounts?.ready
                ? html`<div class="cleanup-ready-banner" role="status">
                    <div>
                      <strong
                        >${this.status.cleanupCounts.ready} cleanup
                        ${this.status.cleanupCounts.ready === 1 ? 'plan is' : 'plans are'} ready for
                        review</strong
                      ><span
                        >The notice period is complete. Your review and confirmation are required
                        before deletion.</span
                      >
                    </div>
                    <a
                      href="#cleanup"
                      class="button"
                      @click=${() => {
                        this.cleanup.state.tab = 'batches';
                        this.cleanup.filterPlans(false, 'ready');
                      }}
                      >Review ready plans</a
                    >
                  </div>`
                : nothing
            }
            ${
              this.admin && this.status?.cleanupCounts?.uncertain
                ? html`<div class="notice">
                    ${this.status.cleanupCounts.uncertain} cleanup
                    ${this.status.cleanupCounts.uncertain === 1 ? 'plan has' : 'plans have'}
                    operations needing verification.
                    <a
                      href="#cleanup"
                      @click=${() => {
                        this.cleanup.state.tab = 'history';
                        this.cleanup.filterPlans(true, 'issues');
                      }}
                      >Review History</a
                    >
                  </div>`
                : nothing
            }
            ${this.loading ? html`<div class="loading"><span class="spinner"></span>Loading your insights…</div>` : this.renderPage(revision)}
          </div>
        </main>
      </div>
      ${this.modal ? keyed(this.modal, this.renderDialog(revision)) : nothing}
      ${this.toast ? html`<div class="toast" role="status">${this.toast}</div>` : nothing}`;
  }

  private renderPage(revision: number) {
    switch (this.page) {
      case 'dashboard':
        return html`<dashboard-page
          .controller=${this.dashboard}
          .revision=${revision}
        ></dashboard-page>`;
      case 'library':
        return html`<library-page
          .controller=${this.library}
          .revision=${revision}
        ></library-page>`;
      case 'people':
        return html`<people-page .controller=${this.people} .revision=${revision}></people-page>`;
      case 'cleanup':
        return html`<cleanup-page
          .controller=${this.cleanup}
          .revision=${revision}
        ></cleanup-page>`;
      case 'exceptions':
        return html`<preservation-page
          .controller=${this.preservation}
          .revision=${revision}
        ></preservation-page>`;
      case 'reports':
        return html`<reports-page
          .controller=${this.reports}
          .revision=${revision}
        ></reports-page>`;
      case 'settings':
        return html`<settings-page
          .controller=${this.settings}
          .revision=${revision}
        ></settings-page>`;
      case 'sync':
        return html`<synchronization-page
          .controller=${this.synchronization}
          .revision=${revision}
        ></synchronization-page>`;
      default:
        return nothing;
    }
  }

  private renderDialog(revision: number) {
    let heading: string;
    let content;
    switch (this.modal) {
      case 'connection':
        heading = 'Configure connection';
        content = html`<connection-form
          .controller=${this.settings}
          .revision=${revision}
        ></connection-form>`;
        break;
      case 'peopleBulk':
        heading = 'Edit selected people';
        content = html`<people-bulk-form
          .controller=${this.people}
          .revision=${revision}
        ></people-bulk-form>`;
        break;
      case 'person':
        heading = 'Manage person & accounts';
        content = html`<person-form
          .controller=${this.people}
          .revision=${revision}
        ></person-form>`;
        break;
      case 'personActivity':
        heading = 'Viewing activity';
        content = html`<person-activity-detail
          .controller=${this.people}
          .revision=${revision}
        ></person-activity-detail>`;
        break;
      case 'personDuplicate':
        heading = 'Review matching profiles';
        content = html`<person-duplicate-review
          .controller=${this.people.duplicates}
          .revision=${revision}
        ></person-duplicate-review>`;
        break;
      case 'account':
        heading = 'Local account';
        content = html`<account-form
          .controller=${this.settings}
          .revision=${revision}
        ></account-form>`;
        break;
      case 'protection':
        heading = 'Preserve a title or collection';
        content = html`<protection-form
          .controller=${this.preservation}
          .revision=${revision}
        ></protection-form>`;
        break;
      case 'recipientReview':
        heading = 'Review captured recipients';
        content = html`<notice-recipient-review
          .controller=${this.reports}
          .revision=${revision}
        ></notice-recipient-review>`;
        break;
      case 'cleanupNotices':
        heading = 'Prepare notices';
        content = html`<cleanup-notice-plan
          .controller=${this.cleanup}
          .revision=${revision}
        ></cleanup-notice-plan>`;
        break;
      case 'cleanupReview':
        heading = 'Final cleanup review';
        content = html`<cleanup-execution-review
          .controller=${this.cleanup}
          .revision=${revision}
        ></cleanup-execution-review>`;
        break;
      case 'cleanupCancel':
        heading =
          this.cleanup.state.actionBatch?.status === 'executing'
            ? 'Stop remaining work?'
            : 'Cancel this cleanup plan?';
        content = html`<cleanup-cancel
          .controller=${this.cleanup}
          .revision=${revision}
        ></cleanup-cancel>`;
        break;
      case 'media':
        heading = this.media.state.detailMedia?.title || '';
        content = html`<media-detail
          .controller=${this.media}
          .revision=${revision}
          @requester-person=${(event: CustomEvent<string>) => {
            const epoch = this.modalEpoch;
            void this.run(async () => {
              const person = await requesterPerson(event.detail);
              if (epoch === this.modalEpoch && this.modal === 'media')
                await this.people.showActivity(person);
            });
          }}
        ></media-detail>`;
        break;
      case 'keep':
        heading = 'Ask to keep this title';
        content = html`<keep-request-form
          .controller=${this.reports}
          .revision=${revision}
        ></keep-request-form>`;
        break;
      case 'keepDecision':
        heading = 'Change keep decision';
        content = html`<keep-decision-form
          .workspace=${this}
          .revision=${revision}
          .request=${this.keepDecisionEdit?.request ?? null}
          .onSave=${this.keepDecisionEdit?.onSave}
        ></keep-decision-form>`;
        break;
      case 'keepBulkDecision':
        heading = 'Review selected keep requests';
        content = html`<keep-bulk-decision-form
          .workspace=${this}
          .revision=${revision}
          .edit=${this.keepBulkDecisionEdit}
        ></keep-bulk-decision-form>`;
        break;
      default:
        heading = this.confirmation.state.confirmTitle;
        content = html`<confirmation-form
          .controller=${this.confirmation}
          .revision=${revision}
        ></confirmation-form>`;
    }
    return html`<lens-dialog
      .workspace=${this}
      .revision=${revision}
      .heading=${heading}
      .content=${content}
    ></lens-dialog>`;
  }
}
customElements.define('lensarr-app', LensarrApp);
