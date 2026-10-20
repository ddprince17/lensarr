import type { ExternalAccount } from '../models/external-account';
import type { LinkableAccount } from '../models/linkable-account';
import type { PeopleState } from '../models/people-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { FeatureController } from './feature-controller';

import type { Person } from '../models/person';
import { api } from '../services/api-client';
export class PeopleController extends FeatureController<PeopleState> {
  private accountRequest?: AbortController;
  private accountEpoch = 0;
  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      people: [],
      formPerson: null,
      mergeTarget: '',
      accountDirectory: [],
      accountsLoading: false,
      accountsError: '',
    });
  }
  async load() {
    this.state.people = await api<Person[]>(`/people${this.workspace.period}`);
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
