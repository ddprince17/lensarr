import type { Session } from '../models/session';
import type { WorkspaceStatus } from '../models/workspace-status';
import { api, setCsrf } from './api-client';

/** Session and background-status requests used by the application shell. */
export class WorkspaceService {
  async refreshSession(signal?: AbortSignal): Promise<Session> {
    const session = await api<Session>('/auth/session', 'GET', undefined, signal);
    setCsrf(session.csrf);
    return session;
  }

  async authenticate(data: FormData, setup: boolean): Promise<Session> {
    await api(setup ? '/auth/setup' : '/auth/login', 'POST', {
      username: data.get('username'),
      password: data.get('password'),
    });
    return this.refreshSession();
  }

  async logout(): Promise<Session> {
    await api('/auth/logout', 'POST');
    return this.refreshSession();
  }

  async readStatus(): Promise<WorkspaceStatus> {
    return api<WorkspaceStatus>('/status');
  }
}
