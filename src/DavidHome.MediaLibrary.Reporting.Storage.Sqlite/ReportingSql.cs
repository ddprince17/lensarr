namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingSql
{
    internal const string Period = """
        period AS MATERIALIZED (
          SELECT * FROM reporting_totals WHERE $all AND ($server IS NULL OR server=$server) /*scope*/
          UNION ALL
          SELECT * FROM reporting_daily WHERE NOT $all AND day>$day AND ($server IS NULL OR server=$server) /*scope*/
          UNION ALL
          SELECT server,item,coalesce(person,''),coalesce(title,''),day,count(*),sum(qualified),sum(title_qualified),
            sum(evidence='nativehistory'),sum(completions),sum(known),count(known),sum(runtime),count(runtime),sum(activity),count(activity),sum(missing),max(started)
          FROM reporting_events WHERE NOT $all AND day=$day AND started>=$since AND ($server IS NULL OR server=$server) /*scope*/ GROUP BY server,item,person,title,day
        )
        """;

    internal static string ScopedPeriod(string predicate) => Period.Replace("/*scope*/", predicate, StringComparison.Ordinal);

    internal const string Titles = """
        , stats AS (
          SELECT title,sum(title_plays) plays,sum(native) native,sum(completions) completions,
            sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,
            sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing
          FROM period GROUP BY title
        ), counters AS (
          SELECT title,sum(plays) provider,max(last) last,max(resume) resume FROM reporting_counters GROUP BY title
        ), history AS (SELECT title,max(last) last FROM reporting_history GROUP BY title),
        viewers AS (
          SELECT title,count(DISTINCT person) viewers FROM (
            SELECT title,person FROM period WHERE person<>''
            UNION ALL SELECT title,person FROM reporting_counters WHERE plays>0 AND person IS NOT NULL AND ($all OR last>=$since)
          ) GROUP BY title
        ), metrics AS (
          SELECT t.*,coalesce(s.plays,0) plays,coalesce(s.native,0) native,coalesce(s.plays,0)+coalesce(s.native,0) recorded,
            CASE WHEN $all THEN c.provider END provider,s.completions,s.known,s.known_n,s.runtime,s.runtime_n,s.activity,s.activity_n,s.missing,
            max(coalesce(h.last,-1e100),coalesce(c.last,-1e100)) last,coalesce(c.resume,0) resume,coalesce(v.viewers,0) viewers
          FROM reporting_titles t LEFT JOIN stats s ON s.title=t.id LEFT JOIN counters c ON c.title=t.id
          LEFT JOIN history h ON h.title=t.id LEFT JOIN viewers v ON v.title=t.id
        )
        """;

    internal const string People = """
        , servers AS (
          SELECT person,server,sum(plays) plays,sum(native) native,sum(records) records,max(last) last,
            sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,
            sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing
          FROM period GROUP BY person,server
        ), newest_plex AS (
          SELECT w.json,row_number() OVER(PARTITION BY json_extract(w.json,'$.connectionId') ORDER BY julianday(json_extract(w.json,'$.observedAt')) DESC,w.id) rank
          FROM documents w JOIN documents c ON c.type='Connection' AND c.id=json_extract(w.json,'$.connectionId')
          WHERE w.type='ServerWatchTime' AND json_extract(c.json,'$.enabled')=1 AND json_extract(c.json,'$.kind')='plex'
            AND json_extract(c.json,'$.serverIdentity')=json_extract(w.json,'$.serverIdentity')
        ), plex AS (
          SELECT a.person,json_extract(w.json,'$.connectionId') server,
            sum(json_extract(u.value,'$.movieSeconds'))/3600.0 movie,sum(json_extract(u.value,'$.seriesSeconds'))/3600.0 series,
            min(julianday(json_extract(w.json,'$.observedAt'))) updated,
            ($all AND json_array_length(c.json,'$.libraryIds')=0 AND coalesce(s.runtime_n,0)+coalesce(s.activity_n,0)=0) applicable
          FROM newest_plex w,json_each(w.json,'$.users') u
          JOIN reporting_accounts a ON a.connection=json_extract(w.json,'$.connectionId') AND a.external=json_extract(u.value,'$.externalUserId')
          JOIN documents c ON c.type='Connection' AND c.id=json_extract(w.json,'$.connectionId')
          LEFT JOIN servers s ON s.person=a.person AND s.server=c.id
          WHERE w.rank=1 AND ($person IS NULL OR a.person=$person) AND ($server IS NULL OR c.id=$server) GROUP BY a.person,c.id
        ), duration_rows AS (
          SELECT s.person,s.server,CASE WHEN p.applicable THEN p.movie+p.series ELSE s.known END known,
            CASE WHEN p.applicable THEN 1 ELSE s.known_n END known_n,
            CASE WHEN p.applicable THEN NULL ELSE s.runtime END runtime,CASE WHEN p.applicable THEN 0 ELSE s.runtime_n END runtime_n,
            CASE WHEN p.applicable THEN NULL ELSE s.activity END activity,CASE WHEN p.applicable THEN 0 ELSE s.activity_n END activity_n,
            CASE WHEN p.applicable THEN 0 ELSE s.missing END missing,coalesce(p.applicable,0) plex_primary,
            CASE WHEN p.applicable THEN 0 ELSE s.known_n END measured_n
          FROM servers s LEFT JOIN plex p ON p.person=s.person AND p.server=s.server
          UNION ALL SELECT p.person,p.server,p.movie+p.series,1,NULL,0,NULL,0,0,1,0 FROM plex p
            WHERE p.applicable AND NOT EXISTS(SELECT 1 FROM servers s WHERE s.person=p.person AND s.server=p.server)
        ), durations AS (
          SELECT person,sum(known) known,sum(known_n) known_n,sum(runtime) runtime,sum(runtime_n) runtime_n,sum(activity) activity,
            sum(activity_n) activity_n,sum(missing) missing,max(plex_primary) plex_primary,sum(measured_n) measured_n
          FROM duration_rows GROUP BY person
        ), references_plex AS (SELECT person,sum(movie) plex_movie,sum(series) plex_series,min(updated) plex_updated FROM plex GROUP BY person),
        stats AS (SELECT person,sum(plays) plays,sum(native) native,max(last) last FROM servers GROUP BY person),
        counters AS (SELECT person,sum(plays) provider,max(last) last FROM reporting_counters WHERE enabled=1 AND plays>0 GROUP BY person),
        unique_titles AS (
          SELECT person,count(DISTINCT title) unique_titles FROM (
            SELECT p.person,p.title FROM period p JOIN reporting_titles t ON t.id=p.title
            UNION ALL SELECT c.person,c.title FROM reporting_counters c JOIN reporting_titles t ON t.id=c.title
              WHERE c.enabled=1 AND c.plays>0 AND ($all OR c.last>=$since)
          ) GROUP BY person
        ), metrics AS (
          SELECT p.*,coalesce(s.plays,0) plays,coalesce(s.native,0) native,coalesce(s.plays,0)+coalesce(s.native,0) recorded,
            CASE WHEN $all THEN c.provider END provider,
            max(coalesce(s.last,-1e100),coalesce(c.last,-1e100)) last,coalesce(u.unique_titles,0) unique_titles,
            d.known,d.known_n,d.runtime,d.runtime_n,d.activity,d.activity_n,d.missing,d.plex_primary,d.measured_n,
            r.plex_movie,r.plex_series,r.plex_updated,
            CASE WHEN coalesce(d.known_n,0)+coalesce(d.runtime_n,0)+coalesce(d.activity_n,0)>0
              THEN coalesce(d.known,0)+coalesce(d.runtime,0)+coalesce(d.activity,0) END hours
          FROM reporting_people p LEFT JOIN stats s ON s.person=p.id LEFT JOIN counters c ON c.person=p.id
          LEFT JOIN unique_titles u ON u.person=p.id LEFT JOIN durations d ON d.person=p.id LEFT JOIN references_plex r ON r.person=p.id
          WHERE p.visible=1
        )
        """;
}
