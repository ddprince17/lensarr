import type { CursorPage } from '../models/cursor-page';
import type { ExternalAccount } from '../models/external-account';
import type { LinkableAccount } from '../models/linkable-account';
import type { PeopleState } from '../models/people-state';
import type { PeoplePageResult } from '../models/people-page-result';
import type { PersonWatchActivity } from '../models/person-watch-activity';
import { PagedListing } from './paged-listing';
import type { PersonActivity } from '../models/person-activity';
import type { WorkspaceHost } from '../models/workspace-host';
import { FeatureController } from './feature-controller';
import { PeopleDuplicatesController } from './people-duplicates-controller';

import type { Person } from '../models/person';
import type { LibraryAccess } from '../models/library-access';
import type { AccessLibrary } from '../models/access-library';
import { api } from '../services/api-client';
export class PeopleController extends FeatureController<PeopleState> {
  readonly accountListing: PagedListing<LinkableAccount>;
  readonly listing: PagedListing<Person>;
  readonly activityListing: PagedListing<PersonWatchActivity>;
  readonly duplicates: PeopleDuplicatesController;
  selected = new Map<string, string>();
  bulkAccess: '' | 'useSyncedAccess' | 'noLibraries' = '';
  bulkNotices = '';
  private activityEpoch = 0;
  private accessEpoch = 0;
  access: LibraryAccess | null = null;
  accessLoading = false;
  accessError = '';
  accessDirty = false;
  accessMode: 'automatic' | 'manual' = 'automatic';
  selectedLibraries = new Map<string, AccessLibrary>();
  selectedLibraryIds = new Set<string>();
  readonly libraryListing: PagedListing<AccessLibrary>;

  selectPerson(person: Person, selected: boolean): void {
    if (selected) this.selected.set(person.id, person.name);
    else this.selected.delete(person.id);
    this.workspace.requestUpdate();
  }
  selectPage(selected: boolean): void {
    for (const person of this.listing.state.items) this.selectPerson(person, selected);
  }
  clearSelection(): void {
    this.selected.clear();
    this.workspace.requestUpdate();
  }
  async openBulk(): Promise<void> {
    this.bulkAccess = '';
    this.bulkNotices = '';
    await this.workspace.openModal('peopleBulk');
  }
  async applyBulk(): Promise<void> {
    const result = await api<{ changed: number; unchanged: number }>('/people/bulk', 'PATCH', {
      ids: [...this.selected.keys()],
      accessAction: this.bulkAccess || null,
      reportEnabled: this.bulkNotices === '' ? null : this.bulkNotices === 'true',
    });
    await this.loadResults();
    this.workspace.notify(`${result.changed} changed, ${result.unchanged} unchanged.`);
  }
  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      people: [],
      results: [],
      platforms: [],
      search: '',
      platform: '',
      activity: 'all',
      sort: 'hours',
      directoryLoading: false,
      directoryError: '',
      activityPerson: null,
      activityReport: null,
      activityTab: 'history',
      activityDays: '',
      activityLoading: false,
      activityError: '',
      formPerson: null,
      accountDirectory: [],
      accountsLoading: false,
      accountsError: '',
    });
    this.libraryListing = new PagedListing(workspace, (query, signal) =>
      api<CursorPage<AccessLibrary>>(`/people/libraries?${query}`, 'GET', undefined, signal),
    );
    this.libraryListing.state.pageSize = 12;
    this.accountListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<LinkableAccount>>(`/external-users?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.accountDirectory = page.items;
      },
    );
    this.listing = new PagedListing(
      workspace,
      (query, signal) => api<PeoplePageResult>(`/people/browse?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.results = page.items;
        this.state.platforms = (page as PeoplePageResult).platforms;
      },
    );
    this.activityListing = new PagedListing(
      workspace,
      async (query, signal) => {
        const person = this.state.activityPerson!;
        const report = await api<PersonActivity>(
          `/people/${encodeURIComponent(person.id)}/activity?${query}`,
          'GET',
          undefined,
          signal,
        );
        return { ...report.activity, report };
      },
      (page) => {
        this.state.activityReport = (page as typeof page & { report: PersonActivity }).report;
      },
    );
    this.duplicates = new PeopleDuplicatesController(workspace, async () => {
      this.listing.reset();
      await this.loadResults();
    });
  }
  async load() {
    await this.loadResults();
  }
  override hostDisconnected(): void {
    this.cancelBrowse();
    this.cancelActivity();
    this.cancelAccountDirectory();
    ++this.accessEpoch;
    this.libraryListing.cancel();
    this.duplicates.listing.cancel();
  }
  cancelBrowse(): void {
    this.listing.cancel();
  }
  private browseQuery(): URLSearchParams {
    const query = new URLSearchParams({
      search: this.state.search,
      activity: this.state.activity,
      sort: this.state.sort,
    });
    if (this.state.platform) query.set('platform', this.state.platform);
    if (this.workspace.days) query.set('days', this.workspace.days);
    return query;
  }
  async loadResults(): Promise<void> {
    await this.listing.load(this.browseQuery());
  }
  searchPeople(search: string): void {
    this.state.search = search;
    this.listing.queue(this.browseQuery());
  }
  filterPeople(key: 'platform' | 'activity' | 'sort' | 'pageSize', value: string): void {
    if (key === 'pageSize') {
      void this.listing.resize(Number(value));
      return;
    }
    this.state[key] = value;
    void this.loadResults();
  }
  clearFilters(): void {
    this.state.search = '';
    this.state.platform = '';
    this.state.activity = 'all';
    void this.loadResults();
  }
  changePage(delta: number): void {
    void this.listing.navigate(delta);
  }
  async managePerson(person: Person): Promise<void> {
    this.state.formPerson = structuredClone(person);
    this.access = null;
    this.accessDirty = false;
    this.accessError = '';
    this.selectedLibraries.clear();
    this.selectedLibraryIds.clear();
    this.libraryListing.reset();
    const epoch = ++this.accessEpoch;
    this.accessLoading = true;
    await this.workspace.openModal('person');
    if (epoch !== this.accessEpoch || this.workspace.modal !== 'person') {
      if (epoch === this.accessEpoch) this.accessLoading = false;
      return;
    }
    await this.readLibraryAccess(person.id, epoch);
  }
  async retryLibraryAccess(): Promise<void> {
    if (!this.state.formPerson || this.accessLoading || this.accessDirty) return;
    this.libraryListing.reset();
    await this.readLibraryAccess(this.state.formPerson.id, ++this.accessEpoch);
  }
  private async readLibraryAccess(personId: string, epoch: number): Promise<void> {
    this.accessLoading = true;
    this.accessError = '';
    this.workspace.requestUpdate();
    try {
      const catalog = this.libraryListing.load(new URLSearchParams({ personId, search: '' }));
      const access = await api<LibraryAccess>(
        `/people/${encodeURIComponent(personId)}/library-access`,
      );
      if (epoch !== this.accessEpoch || this.workspace.modal !== 'person') return;
      this.access = access;
      this.accessMode = access.mode;
      this.selectedLibraryIds = new Set(access.libraryIds);
      for (const library of access.libraries) {
        if (access.libraryIds.includes(library.id)) this.selectedLibraries.set(library.id, library);
      }
      await catalog;
    } catch (error) {
      if (epoch === this.accessEpoch)
        this.accessError =
          error instanceof Error ? error.message : 'Library access could not be loaded.';
    } finally {
      if (epoch === this.accessEpoch) this.accessLoading = false;
      this.workspace.requestUpdate();
    }
  }
  async showActivity(person: Person): Promise<void> {
    this.cancelActivity();
    const epoch = this.activityEpoch;
    this.state.activityPerson = person;
    this.state.activityReport = null;
    this.activityListing.reset();
    this.state.activityTab = 'history';
    this.state.activityDays = '';
    this.state.activityLoading = true;
    this.state.activityError = '';
    await this.workspace.openModal('personActivity');
    if (epoch === this.activityEpoch && this.workspace.modal === 'personActivity')
      await this.loadActivity();
  }
  cancelActivity(): void {
    ++this.activityEpoch;
    this.activityListing.cancel();
    this.state.activityLoading = false;
  }
  async loadActivity(): Promise<void> {
    if (!this.state.activityPerson || this.workspace.modal !== 'personActivity') return;
    const epoch = ++this.activityEpoch;
    this.state.activityLoading = true;
    this.state.activityError = '';
    const query = new URLSearchParams();
    if (this.state.activityDays) query.set('days', this.state.activityDays);
    await this.activityListing.load(query);
    if (epoch === this.activityEpoch) {
      this.state.activityLoading = false;
      this.state.activityError = this.activityListing.state.error;
    }
  }

  changeActivityPeriod(days: string): void {
    this.state.activityDays = days;
    void this.loadActivity();
  }

  async saveProfile(p: Person): Promise<void> {
    if (this.accessDirty && (!this.access || this.accessLoading || this.accessError))
      throw new Error('Reload and review library access before saving its changed selection.');
    const { allowedLibraryIds: _ids, libraryAccessConfirmed: _confirmed, ...profile } = p;
    await api(`/people/${encodeURIComponent(p.id)}`, 'PUT', {
      ...profile,
      ...(this.accessDirty && this.access
        ? {
            libraryAccess: {
              mode: this.accessMode,
              libraryIds: this.accessMode === 'manual' ? [...this.selectedLibraryIds] : [],
              revision: this.access.revision,
            },
          }
        : {}),
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
  async loadAccountDirectory(search = ''): Promise<void> {
    await this.accountListing.load(new URLSearchParams({ search }));
  }
  searchAccounts(search: string): void {
    this.accountListing.queue(new URLSearchParams({ search }));
  }
  cancelAccountDirectory(): void {
    this.accountListing.cancel();
  }
  async linkAccount(a: LinkableAccount, target: string): Promise<void> {
    await api(`/external-users/${encodeURIComponent(a.id)}/person`, 'PUT', {
      personId: target,
      previousPersonId: a.personId,
    });
    if (this.state.formPerson?.id === target)
      this.state.formPerson = {
        ...this.state.formPerson,
        accounts: [...this.state.formPerson.accounts.filter((account) => account.id !== a.id), a],
      };
    await Promise.all([this.load(), this.loadAccountDirectory()]);
  }
  async unlinkAccount(a: ExternalAccount, personId: string): Promise<void> {
    await api(
      `/external-users/${encodeURIComponent(a.id)}/person?personId=${encodeURIComponent(personId)}`,
      'DELETE',
    );
    if (this.state.formPerson?.id === personId)
      this.state.formPerson = {
        ...this.state.formPerson,
        accounts: this.state.formPerson.accounts.filter((account) => account.id !== a.id),
      };
    await Promise.all([this.load(), this.loadAccountDirectory()]);
  }
}
