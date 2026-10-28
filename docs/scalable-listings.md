# Bounded reporting listings

Listing requests must not deserialize the document collection or build a library-wide snapshot. SQLite owns search, filtering, ordering and selection. Playback selection is indexed at write time, with all-time totals and daily summaries kept separately from provider counters and Plex server totals. The existing source precedence and duration rules remain authoritative.

The index is rebuilt in title/playback partitions when upgrading an existing database. Subsequent document transactions update the affected partitions atomically. Each document transaction updates its index atomically; readers never see a partially updated index. A sync can contain several transactions, so live reports may change until the import finishes. Reporting data remains derived and rebuildable; document records retain their original meaning.

Listings use bounded keyset queries and one look-ahead row. An opaque cursor carries the ordering boundary and the reporting instant. The UI offers a current page, a page-size selector, Previous and Next; it does not request an exact count or download every record to compute a page count. Search, filters, sort and reporting-period changes reset navigation and cancel stale requests.

The local-account directory queries ASP.NET Core Identity's EF Core user and role tables in its separate SQLite database. It uses bounded username/ID cursors protected by ASP.NET Core Data Protection, selects safe account fields only and reads at most one page plus one look-ahead account. Credentials, security stamps and tokens are never included in account-directory responses.

Duplicate-profile suggestions use a derived email/person index built from valid normalized profile and canonical account emails. SQLite selects one unresolved partner for each matching profile, excludes reviewed keep-separate pairs, and returns one page plus one look-ahead row. Search and paging read metadata only; they do not read raw watches or calculate viewing totals. The index updates with account/profile transactions and is rebuilt from metadata at startup, including for existing databases. Merges retain profile aliases and update canonical account ownership atomically so subsequent metric reads use the existing deduplication rules.

Visual treatment follows the existing quiet green workspace: compact controls above the results and a shared, accessible footer. Loading retains context, disables navigation while a request is pending, and exposes an accessible status. Empty and failed pages provide explicit recovery. Searchable selection controls keep their existing dropdown interaction while fetching bounded result pages.

The cleanup browsing index is advisory. Creating, approving and executing a deletion still revalidates current metadata, playback evidence, preservation rules and file inventories through the existing safety workflow.

Database work still depends on matching data and index selectivity; pagination cannot make arbitrary aggregate queries constant time. Daily summaries and indexes bound application memory and avoid repeatedly reading raw playback history for listings.

## Visual direction

Keep the established media workspace palette: paper `#f5f6f3`, surface `#ffffff`, ink `#273732`, secondary text `#7c8580`, dividers `#e6eae4`, and green `#315c4b`, with the existing system/light/dark counterparts. Retain Inter/Segoe UI and the existing type scale. Controls align with the left edge of their results; navigation stays together on the right and wraps below on mobile.

```text
Search / filters / sort
Result cards or table
[Current-page status]       [Per page 24] [Page 2] [Previous] [Next]
```

The review favors one quiet footer over adding numbered page buttons, additional cards, or a new visual theme. Counts describe the current page. Loading and failed requests have explicit states rather than displaying a successful empty-result message. Dialog file inventories and viewer history use the same controls.

## Practical scope

Summary tables bound listing allocations and reduce repeated work; SQL aggregation and substring search still depend on matching data. Source-precedence updates run in affected item partitions, and large configuration changes can require re-evaluating existing evidence. Cursors anchor the reporting period and include a unique ordering key; they do not freeze data across an import. Existing catalog reconciliation, AI catalog proposals, dashboard aggregation and destructive revalidation remain separate operations with their own data requirements.

The implementation follows SQLite's [scrolling-window query guidance](https://www.sqlite.org/rowvalue.html#scrolling_window_queries). Connections select [file-backed temporary storage](https://www.sqlite.org/pragma.html#pragma_temp_store) with a small temporary page cache so large query intermediates can spill to disk.
