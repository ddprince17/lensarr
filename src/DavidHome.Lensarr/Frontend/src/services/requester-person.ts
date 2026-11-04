import type { PersonActivity } from '../models/person-activity';
import { api } from './api-client';

/** Uses the existing authorized People read before opening its normal activity dialog. */
export async function requesterPerson(id: string) {
  const report = await api<PersonActivity>(`/people/${encodeURIComponent(id)}/activity?pageSize=1`);
  return report.person;
}
