# Finding features in Lensarr

This guide uses the labels displayed in the application. The sidebar is the main navigation; Settings has its own tabs. Feature names in architecture documents and API routes can differ from these labels.

## Sidebar

| Menu item | Available to | What it opens |
| --- | --- | --- |
| Overview | Signed-in users | Library totals, viewing activity, popular titles and active viewers. Viewer accounts see their authorized personal statistics. |
| Media library | Signed-in users | Searchable movie/series inventory and title details. Administrators can inspect files and viewing evidence. |
| People | Signed-in users | Searchable people and viewing activity. Administrators can manage profiles, link accounts and review duplicate suggestions. Viewer accounts see their linked profile. |
| Library cleanup | Administrators | Cleanup conditions, eligible/ineligible titles, space estimates and reviewed deletion batches. |
| Preservation rules | Administrators | Individual-title protections, nested metadata rules and optional AI proposals. |
| Removal notices | Signed-in users | Administrators prepare recipient reports and manage notices/keep requests. Viewer accounts see their available personal notices. |
| Sync status | Administrators | Per-connection progress, paged import history, counts, warnings and technical failure details. |
| Settings | Administrators | The configuration tabs below. |

On narrow screens, open the menu button in the top bar to show the sidebar. Administrator-only pages are hidden for viewer accounts. Check the account role under **Settings → Access & accounts** when signed in as an administrator.

## Settings tabs

| Tab | Controls |
| --- | --- |
| Connections | Add/configure Plex, Jellyfin, Tautulli, Seerr, Radarr and Sonarr; select libraries, shared media, optional estimates and deletion permissions. |
| Reporting & email | Public application URL, synchronization interval, playback qualification, notice period and SMTP settings. |
| AI assistance | Enable OpenAI assistance, select or enter a model, and configure the API key. |
| Access & accounts | Add/edit local sign-in accounts, administrator/viewer roles, linked people and disabled status. |
| Activity log | Searchable administrator audit history. |

**Local accounts**, **SMTP**, **AI**, and **Activity log** are reached through these tabs. They are not additional sidebar entries. **Test & save connection** validates a connection from its Configure dialog; the connection cards expose Configure and Disable.

## Shared media connections

Open **Settings → Connections → Configure** on Plex or Jellyfin. Under **Shared media connections**, type a connection name or platform, or open the dropdown arrow to browse. Select an existing connection, choose **Link**, then save the form. Adding a connection includes its existing shared-media peers; they are listed before saving. Each row has **Remove**, and saving applies the updated membership from either side. Other members left together continue sharing with each other.

The link declares that these servers use the same underlying media assets. Matching filenames and extensions identify the same file within the same movie or numbered episode, even when directory paths differ. Known size conflicts, repeated filenames for different paths in one movie/episode, and incomplete episode identities remain unresolved for cleanup. Advanced path mappings are available for folder-specific sharing; connection links take precedence. Removing a connection link leaves any separately configured advanced mappings in place.

## Details and conditional controls

There is no separate **Duplicates** sidebar entry. For person profiles, open **People** as an administrator and expand **Possible duplicate profiles** above the search/filter toolbar. The panel appears when unresolved email or username matches exist or its check failed; it is hidden when there are no matches. Each suggestion explains whether the profiles share an email, the same username or similar usernames. Username matches always require your review. Choose **Review profiles**, select the profile to keep, then **Combine profiles** to confirm. **Dismiss suggestion** keeps the pair separate and hides it across refreshes and future imports. An API documentation link ending in `/api/v1/people/duplicates` returns JSON for that panel. Shared media files are managed through the connection settings described above.

- **Media library → title** opens a dialog with viewing activity and provider/file details. Administrators can choose Preserve from title details.
- **Who watched** lists people with at least one recorded play in the selected reporting period. The title's viewer count uses the same rule. All-time provider counters or older last-played dates alone do not add rows; native plays with unknown duration remain visible.
- Estimated watch hours retain **≈**. In tables, expand **Time breakdown** for the known/estimated portions, assumptions and unavailable durations. Descriptive text wraps within desktop columns; on narrow screens, scroll the table horizontally without moving the rest of the page.
- **People → View activity** opens Watch history, Sources & calculations and Linked accounts. Activity opens with **All recorded history**, independently of the People page's reporting period. Use **Activity period** to narrow it, or **Next** and **Previous** to browse older watches. Native Plex records remain available when Tautulli has no overlapping session; matching richer records replace duplicate native watches. **Manage profile** edits the profile and its account links. Possible duplicate profiles appears for administrators when matches exist or the check needs attention.
- Episode history shows the series, provider-reported season and episode numbers when available. Season zero appears as **Specials**; missing numbering stays explicit. Repeat plays have separate dated rows. **Reported progress** is captured playback evidence; missing progress stays **Progress not reported**. A qualified measured play, progress position or runtime estimate does not by itself prove the episode was finished.
- After updating, sync the associated Tautulli connection to refresh selection of retained Plex history. Records that the providers no longer retain and Lensarr never imported cannot be reconstructed.
- **Library cleanup** contains reviewed batches. **Removal notices** uses those batches for recipient previews, exports, sending and keep-request review. These are actions within the pages, not separate menu items.
- **Sync status → View details** opens one import. Failed imports offer Technical details; older failures can report that exception diagnostics were not recorded.
- AI proposals require enabled AI assistance and a configured API key. Provider, AI and email operations are restricted in demo mode.

Earlier planning labels **Dashboard**, **Library**, **Cleanup**, **Exceptions** and **Reports** correspond to **Overview**, **Media library**, **Library cleanup**, **Preservation rules** and **Removal notices** respectively. Internal route identifiers such as `#exceptions` retain their technical names; the visible menu uses the labels above.
