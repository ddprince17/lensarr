namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingDashboardSql
{
    // Use the same source precedence and period summaries as title and person reporting.
    // Unmapped history still contributes duration; current-title counts are restricted separately.
    internal const string Durations = """
        , sessions AS (
          SELECT server,sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,
            sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing FROM period GROUP BY server
        ), newest_plex AS (
          SELECT w.json,row_number() OVER(PARTITION BY c.id ORDER BY julianday(json_extract(w.json,'$.observedAt')) DESC,w.id) rank
          FROM documents w JOIN documents c ON c.type='Connection' AND c.id=json_extract(w.json,'$.connectionId')
          WHERE w.type='ServerWatchTime' AND json_extract(c.json,'$.enabled')=1 AND json_extract(c.json,'$.kind')='plex'
            AND json_extract(c.json,'$.serverIdentity')=json_extract(w.json,'$.serverIdentity')
        ), plex AS (
          SELECT c.id server,sum(json_extract(u.value,'$.movieSeconds'))/3600.0 movie,
            sum(json_extract(u.value,'$.seriesSeconds'))/3600.0 series,julianday(json_extract(w.json,'$.observedAt')) updated,
            ($all AND json_array_length(c.json,'$.libraryIds')=0 AND coalesce(s.runtime_n,0)+coalesce(s.activity_n,0)=0) applicable
          FROM newest_plex w,json_each(w.json,'$.users') u
          JOIN documents c ON c.type='Connection' AND c.id=json_extract(w.json,'$.connectionId')
          LEFT JOIN sessions s ON s.server=c.id WHERE w.rank=1 GROUP BY c.id
        ), durations AS (
          SELECT s.server,CASE WHEN p.applicable THEN p.movie+p.series ELSE s.known END known,
            CASE WHEN p.applicable THEN 1 ELSE s.known_n END known_n,
            CASE WHEN p.applicable THEN NULL ELSE s.runtime END runtime,CASE WHEN p.applicable THEN 0 ELSE s.runtime_n END runtime_n,
            CASE WHEN p.applicable THEN NULL ELSE s.activity END activity,CASE WHEN p.applicable THEN 0 ELSE s.activity_n END activity_n,
            CASE WHEN p.applicable THEN 0 ELSE s.missing END missing,coalesce(p.applicable,0) plex_primary,
            CASE WHEN p.applicable THEN 0 ELSE s.known_n END measured_n,p.movie plex_movie,p.series plex_series,p.updated plex_updated
          FROM sessions s LEFT JOIN plex p ON p.server=s.server
          UNION ALL SELECT p.server,CASE WHEN p.applicable THEN p.movie+p.series END,p.applicable,
            NULL,0,NULL,0,0,p.applicable,0,p.movie,p.series,p.updated FROM plex p
            WHERE NOT EXISTS(SELECT 1 FROM sessions s WHERE s.server=p.server)
        )
        SELECT * FROM durations
        UNION ALL SELECT NULL,sum(known),sum(known_n),sum(runtime),sum(runtime_n),sum(activity),sum(activity_n),sum(missing),
          max(plex_primary),sum(measured_n),sum(plex_movie),sum(plex_series),min(plex_updated) FROM durations
        """;
}
