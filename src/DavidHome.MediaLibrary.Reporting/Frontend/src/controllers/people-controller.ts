import type { ExternalAccount } from '../models/external-account';
import type { LinkableAccount } from '../models/linkable-account';
import type { PeopleState } from '../models/people-state';
import type { PeoplePageResult } from '../models/people-page-result';
import type { PersonActivity } from '../models/person-activity';
import type { WorkspaceHost } from '../models/workspace-host';
import { FeatureController } from './feature-controller';

import type { Person } from '../models/person';
import { api } from '../services/api-client';
export class PeopleController extends FeatureController<PeopleState> {
  private accountRequest?: AbortController;
  private accountEpoch = 0;
  private browseRequest?: AbortController;
  private browseEpoch = 0;
  private searchTimer?: ReturnType<typeof setTimeout>;
  private activityRequest?: AbortController;
  private activityEpoch = 0;
  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      people: [],
      results: [],
      total: 0,
      totalPeople: 0,
      platforms: [],
      search: '',
      platform: '',
      activity: 'all',
      sort: 'hours',
      page: 1,
      pageSize: 12,
      loading: false,
      error: '',
      directoryLoading: false,
      directoryError: '',
      activityPerson: null,
      activityReport: null,
      activityPage: 1,
      activityTab: 'history',
      activityLoading: false,
      activityError: '',
      formPerson: null,
      mergeTarget: '',
      accountDirectory: [],
      accountsLoading: false,
      accountsError: '',
    });
  }
  async load() {
    await this.loadResults();
  }
  override hostDisconnected(): void {
    this.cancelBrowse();
    this.cancelActivity();
    this.cancelAccountDirectory();
  }
  cancelBrowse(): void {
    clearTimeout(this.searchTimer);
    ++this.browseEpoch;
    this.browseRequest?.abort();
    this.browseRequest = undefined;
    this.state.loading = false;
  }
  async loadResults(): Promise<void> {
    this.cancelBrowse();
    const epoch = this.browseEpoch;
    const request = new AbortController();
    this.browseRequest = request;
    const query = new URLSearchParams({
      search: this.state.search,
      activity: this.state.activity,
      sort: this.state.sort,
      page: String(this.state.page),
      pageSize: String(this.state.pageSize),
    });
    if (this.state.platform) query.set('platform', this.state.platform);
    if (this.workspace.days) query.set('days', this.workspace.days);
    this.state.loading = true;
    this.state.error = '';
    try {
      const result = await api<PeoplePageResult>(
        `/people/browse?${query}`,
        'GET',
        undefined,
        request.signal,
      );
      if (epoch !== this.browseEpoch) return;
      this.state.results = result.items;
      this.state.total = result.total;
      this.state.totalPeople = result.totalPeople;
      this.state.platforms = result.platforms;
      this.state.page = result.page;
      this.state.pageSize = result.pageSize;
    } catch (error) {
      if (!request.signal.aborted && epoch === this.browseEpoch)
        this.state.error = (error as Error).message;
    } finally {
      if (epoch === this.browseEpoch) {
        this.state.loading = false;
        this.browseRequest = undefined;
      }
    }
  }
  searchPeople(search: string): void {
    this.cancelBrowse();
    this.state.search = search;
    this.state.page = 1;
    this.state.loading = true;
    this.searchTimer = setTimeout(() => void this.loadResults(), 300);
  }
  filterPeople(key: 'platform' | 'activity' | 'sort' | 'pageSize', value: string): void {
    if (key === 'pageSize') this.state.pageSize = Number(value);
    else this.state[key] = value;
    this.state.page = 1;
    void this.loadResults();
  }
  clearFilters(): void {
    this.state.search = '';
    this.state.platform = '';
    this.state.activity = 'all';
    this.state.page = 1;
    void this.loadResults();
  }
  changePage(delta: number): void {
    this.state.page = Math.max(
      1,
      Math.min(
        this.state.page + delta,
        Math.max(1, Math.ceil(this.state.total / this.state.pageSize)),
      ),
    );
    void this.loadResults();
  }
  async managePerson(person: Person): Promise<void> {
    this.state.formPerson = structuredClone(person);
    this.state.mergeTarget = '';
    this.state.directoryLoading = true;
    this.state.directoryError = '';
    await this.workspace.openModal('person');
    await this.refreshDirectory();
  }
  async refreshDirectory(): Promise<void> {
    this.state.directoryLoading = true;
    this.state.directoryError = '';
    try {
      await this.loadDirectory();
    } catch (error) {
      this.state.directoryError = (error as Error).message;
    } finally {
      this.state.directoryLoading = false;
    }
  }
  async showActivity(person: Person): Promise<void> {
    this.cancelActivity();
    const epoch = this.activityEpoch;
    this.state.activityPerson = person;
    this.state.activityReport = null;
    this.state.activityPage = 1;
    this.state.activityTab = 'history';
    this.state.activityLoading = true;
    this.state.activityError = '';
    await this.workspace.openModal('personActivity');
    if (epoch === this.activityEpoch && this.workspace.modal === 'personActivity')
      await this.loadActivity();
  }
  cancelActivity(): void {
    ++this.activityEpoch;
    this.activityRequest?.abort();
    this.activityRequest = undefined;
    this.state.activityLoading = false;
  }
  async loadActivity(): Promise<void> {
    this.cancelActivity();
    const person = this.state.activityPerson;
    if (!person || this.workspace.modal !== 'personActivity') return;
    const epoch = this.activityEpoch;
    const request = new AbortController();
    this.activityRequest = request;
    this.state.activityLoading = true;
    this.state.activityError = '';
    const query = new URLSearchParams({ page: String(this.state.activityPage), pageSize: '20' });
    if (this.workspace.days) query.set('days', this.workspace.days);
    try {
      const result = await api<PersonActivity>(
        `/people/${encodeURIComponent(person.id)}/activity?${query}`,
        'GET',
        undefined,
        request.signal,
      );
      if (epoch === this.activityEpoch && this.workspace.modal === 'personActivity') {
        this.state.activityReport = result;
        this.state.activityPage = result.activity.page;
      }
    } catch (error) {
      if (
        !request.signal.aborted &&
        epoch === this.activityEpoch &&
        this.workspace.modal === 'personActivity'
      )
        this.state.activityError = (error as Error).message;
    } finally {
      if (epoch === this.activityEpoch) {
        this.state.activityLoading = false;
        this.activityRequest = undefined;
      }
    }
  }
  async loadDirectory() {
    this.state.people = await api<Person[]>('/people');
  }

  async saveProfile(p: Person): Promise<void> {
    await api(`/people/${p.id}`, 'PUT', p);
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
  async loadAccountDirectory(): Promise<void> {
    this.cancelAccountDirectory();
    const person = this.state.formPerson;
    if (!person || this.workspace.modal !== 'person') return;
    const epoch = this.accountEpoch;
    const personId = person.id;
    const request = new AbortController();
    this.accountRequest = request;
    this.state.accountsLoading = true;
    this.state.accountsError = '';
    try {
      const directory = await api<LinkableAccount[]>(
        '/external-users',
        'GET',
        undefined,
        request.signal,
      );
      if (
        epoch === this.accountEpoch &&
        this.workspace.modal === 'person' &&
        this.state.formPerson &&
        this.state.formPerson.id === personId
      ) {
        this.state.accountDirectory = directory;
        this.state.formPerson = {
          ...this.state.formPerson,
          accounts: directory.filter((account) => account.personId === personId),
        };
      }
    } catch (error) {
      if (
        !request.signal.aborted &&
        epoch === this.accountEpoch &&
        this.workspace.modal === 'person'
      )
        this.state.accountsError = (error as Error).message;
    } finally {
      if (epoch === this.accountEpoch) {
        this.state.accountsLoading = false;
        this.accountRequest = undefined;
      }
    }
  }
  cancelAccountDirectory(): void {
    ++this.accountEpoch;
    this.accountRequest?.abort();
    this.accountRequest = undefined;
    this.state.accountsLoading = false;
  }
  async linkAccount(a: LinkableAccount, target: string): Promise<void> {
    await api(`/external-users/${encodeURIComponent(a.id)}/person`, 'PUT', {
      personId: target,
      previousPersonId: a.personId,
    });
    await Promise.all([this.load(), this.loadAccountDirectory()]);
  }
  async unlinkAccount(a: ExternalAccount, personId: string): Promise<void> {
    await api(
      `/external-users/${encodeURIComponent(a.id)}/person?personId=${encodeURIComponent(personId)}`,
      'DELETE',
    );
    await Promise.all([this.load(), this.loadAccountDirectory()]);
  }
  async mergeProfile(p: Person): Promise<void> {
    await api(`/people/${p.id}/merge`, 'POST', {
      targetPersonId: this.state.mergeTarget,
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
}
