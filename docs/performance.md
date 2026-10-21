# Reporting performance

The 2026-10-20 investigation reproduced slow reporting with both Plex and Jellyfin enabled. The imported data contained 8,947 source items, 34,984 usage counters, 913 playback events, 142 imported people and 1,132 logical titles. Only 355 counters contained playback, a last-played date or a resume position.

## Findings

SQLite already uses its `(type,id)` primary-key index when reading an entity type. Reading the raw counter documents took about 67 ms. Deserializing the complete reporting snapshot was more expensive, but the largest delays occurred afterward:

- People repeatedly scanned every usage counter and computed cryptographic account keys for each imported person. One projection took about 4.2 seconds and allocated 2.8 GiB.
- A title's viewer list computed metrics for the entire library separately for each person. This deferred work ran during JSON serialization and took about 8.4 seconds, in addition to reading the snapshot.
- Catalog reconciliation searched every source item again for each series.
- Overview requested a full cleanup preview after loading the dashboard, reading another snapshot and transferring every candidate merely to display a count and total size.

Reporting now builds account, source, title and evidence indexes within each request. People share a duration calculator, a title's viewers are projected from that title's grouped evidence, and series episodes are indexed once. Overview receives an administrator-only `cleanupSummary` from the dashboard request. It uses the existing eligibility evaluator and still reads current pending keep requests and uncertain deletion outcomes.

The database schema is unchanged. Each request reads current persisted evidence; indexes are not retained across requests. A relational reporting projection could reduce document deserialization at greater scale, but replacing storage was not necessary to address these delays.

## Measurements

Sequential Chrome runs compared the previous and updated production publishes using isolated copies of the same imported dataset. Demo mode disabled provider calls. Both copies used the same machine and fallback artwork; these timings cover reporting and UI loading rather than downloading provider images. API rows below are warmed requests and include response serialization and transfer.

| Operation | Before | After |
| --- | ---: | ---: |
| Overview, login through completed page load | 6.39 s | 0.85 s |
| People page load | 5.31 s | 0.97 s |
| Dashboard API, 30 days | 4.42 s | 0.74 s |
| Dashboard API, all history | 4.09 s | 0.68 s |
| People API, 30 days | 4.06 s | 0.27 s |
| Title viewers API, 30 days | 8.63 s | 0.28 s |
| Library API, 25 titles | 0.37 s | 0.38 s |

These are individual local measurements, not throughput guarantees. Library paging was already relatively fast. The optimized People calculation, excluding snapshot loading, allocated about 11 MiB instead of 2.8 GiB. Complete-snapshot reading and JSON deserialization remain a material part of reporting latency.

At a fixed reporting instant, serialized title and person metrics matched the previous implementation byte for byte for both 30-day and all-history windows. This includes source precedence, independent-server evidence, watch-hour estimates and their provenance. New regression fixtures exercise 140 people and 70,000 counters, check bounded report allocations and verify retained identity links, merged accounts, fresh settings and the administrator-only cleanup summary.

The running development host must be rebuilt and restarted to load the updated backend and frontend static-asset manifest.
