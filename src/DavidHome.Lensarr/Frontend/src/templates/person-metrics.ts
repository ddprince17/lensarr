import { html } from 'lit';
import type { Person } from '../models/person';
import { number } from '../utils/formatting';
import { watchHours } from './watch-hours';

export function personMetrics(person: Person) {
  return html`<div class="person-stats">
    <div>
      <strong>${watchHours(person.watchHours, person.watchTime)}</strong><span>Watch hours</span>
    </div>
    <div><strong>${number(person.recordedPlays)}</strong><span>Recorded plays</span></div>
    <div><strong>${number(person.uniqueTitles)}</strong><span>Unique titles</span></div>
  </div>`;
}
