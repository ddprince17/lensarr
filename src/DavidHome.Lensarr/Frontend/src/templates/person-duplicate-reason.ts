import { html } from 'lit';
import type { PersonDuplicate } from '../models/person-duplicate';

export function personDuplicateReason(match: PersonDuplicate) {
  const username = match.username;
  return html`<span class="duplicate-match-label"
      >${username ? (username.exact ? 'Same username' : 'Similar usernames') : 'Shared email'}:</span
    >
    <span class="duplicate-match-values"
      >${
        username
          ? username.first === username.second
            ? username.first
            : html`${username.first}<span class="muted"> and </span>${username.second}`
          : match.email
      }</span
    >`;
}
