namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingSchema
{
    internal const string Sql = """
        CREATE INDEX IF NOT EXISTS reporting_source_parent ON documents(
            json_extract(json,'$.connectionId'),json_extract(json,'$.seriesExternalId'),id) WHERE type='SourceItem';
        CREATE INDEX IF NOT EXISTS reporting_source_external ON documents(
            json_extract(json,'$.connectionId'),json_extract(json,'$.externalId')) WHERE type='SourceItem';
        CREATE INDEX IF NOT EXISTS reporting_event_partition ON documents(
            json_extract(json,'$.mediaServerConnectionId'),json_extract(json,'$.externalItemId'),id) WHERE type='PlayEvent';
        CREATE INDEX IF NOT EXISTS reporting_event_latest ON documents(json_extract(json,'$.mediaServerConnectionId'),json_extract(json,'$.externalItemId'),
            coalesce(julianday(json_extract(json,'$.endedAt')),julianday(json_extract(json,'$.startedAt'))) DESC) WHERE type='PlayEvent';
        CREATE INDEX IF NOT EXISTS reporting_event_user ON documents(
            json_extract(json,'$.connectionId'),json_extract(json,'$.externalUserId')) WHERE type='PlayEvent';
        CREATE INDEX IF NOT EXISTS reporting_request_user ON documents(json_extract(json,'$.connectionId'),json_extract(json,'$.externalUserId')) WHERE type='MediaRequest';
        CREATE INDEX IF NOT EXISTS reporting_request_tmdb ON documents(json_extract(json,'$.kind'),json_extract(json,'$.tmdbId'),id) WHERE type='MediaRequest';
        CREATE INDEX IF NOT EXISTS reporting_request_tvdb ON documents(json_extract(json,'$.kind'),json_extract(json,'$.tvdbId'),id) WHERE type='MediaRequest';
        CREATE INDEX IF NOT EXISTS reporting_counter_item ON documents(
            json_extract(json,'$.connectionId'),json_extract(json,'$.externalItemId')) WHERE type='UsageCounter';
        CREATE INDEX IF NOT EXISTS reporting_counter_user ON documents(
            json_extract(json,'$.connectionId'),json_extract(json,'$.externalUserId')) WHERE type='UsageCounter';
        CREATE INDEX IF NOT EXISTS reporting_account_person ON documents(json_extract(json,'$.personId'),id) WHERE type='ExternalUser';
        CREATE INDEX IF NOT EXISTS reporting_duplicate_decision ON documents(json_extract(json,'$.email'),json_extract(json,'$.firstPersonId'),json_extract(json,'$.secondPersonId')) WHERE type='PersonDuplicateDecision';
        CREATE TABLE IF NOT EXISTS reporting_person_emails(email TEXT NOT NULL,person TEXT NOT NULL,PRIMARY KEY(email,person));
        CREATE INDEX IF NOT EXISTS reporting_distinct_people ON documents(json_extract(json,'$.firstPersonId'),json_extract(json,'$.secondPersonId')) WHERE type='PersonDuplicateDecision';
        CREATE TABLE IF NOT EXISTS reporting_person_names(normalized TEXT NOT NULL,name TEXT NOT NULL,person TEXT NOT NULL,PRIMARY KEY(person,normalized,name));
        CREATE INDEX IF NOT EXISTS reporting_person_names_length ON reporting_person_names(length(normalized),person);
        CREATE INDEX IF NOT EXISTS reporting_keep_item ON documents(json_extract(json,'$.itemKey'),json_extract(json,'$.status')) WHERE type='KeepRequest';
        CREATE INDEX IF NOT EXISTS reporting_sync_seek ON documents(julianday(json_extract(json,'$.queuedAt')) DESC,id) WHERE type='SyncRun';
        CREATE INDEX IF NOT EXISTS reporting_sync_filter ON documents(json_extract(json,'$.connectionId'),json_extract(json,'$.status'),julianday(json_extract(json,'$.queuedAt')) DESC,id) WHERE type='SyncRun';
        CREATE INDEX IF NOT EXISTS reporting_document_at ON documents(julianday(json_extract(json,'$.at')) DESC,id) WHERE type='AuditEntry';
        CREATE INDEX IF NOT EXISTS reporting_batch_created ON documents(julianday(json_extract(json,'$.createdAt')) DESC,id) WHERE type='CleanupBatch';
        CREATE INDEX IF NOT EXISTS reporting_delivery_batch ON documents(json_extract(json,'$.batchId'),json_extract(json,'$.batchRevision'),json_extract(json,'$.status')) WHERE type='ReportDelivery';
        CREATE INDEX IF NOT EXISTS reporting_ready_batch ON documents(json_extract(json,'$.batchId'),json_extract(json,'$.revision')) WHERE type='CleanupReadyNotification';
        CREATE INDEX IF NOT EXISTS reporting_delivery_created ON documents(julianday(json_extract(json,'$.createdAt')) DESC,id) WHERE type='ReportDelivery';
        CREATE INDEX IF NOT EXISTS reporting_keep_created ON documents(julianday(json_extract(json,'$.createdAt')) DESC,id) WHERE type='KeepRequest';
        CREATE INDEX IF NOT EXISTS reporting_keep_person_created ON documents(json_extract(json,'$.personId'),julianday(json_extract(json,'$.createdAt')) DESC,id) WHERE type='KeepRequest';
        CREATE INDEX IF NOT EXISTS reporting_document_name ON documents(upper(json_extract(json,'$.name')),id) WHERE type='Protection';
        CREATE INDEX IF NOT EXISTS reporting_notice_ack_person ON documents(json_extract(json,'$.personId'),id)
            WHERE type='NoticeRecipientAcknowledgement';
        CREATE INDEX IF NOT EXISTS reporting_notice_claim_recipient ON documents(json_extract(json_extract(json,'$.detail'),'$.batchId'),json_extract(json_extract(json,'$.detail'),'$.personId'))
            WHERE type='AuditEntry' AND json_extract(json,'$.action')='notice.smtp.claimed';
        CREATE INDEX IF NOT EXISTS reporting_notice_claim_delivery ON documents(json_extract(json_extract(json,'$.detail'),'$.deliveryId'))
            WHERE type='AuditEntry' AND json_extract(json,'$.action')='notice.smtp.claimed';
        CREATE TABLE IF NOT EXISTS reporting_membership(source TEXT PRIMARY KEY,title TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_membership_title ON reporting_membership(title,source);
        CREATE TABLE IF NOT EXISTS reporting_items(
            id TEXT PRIMARY KEY,connection TEXT NOT NULL,external TEXT NOT NULL,title TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_items_external ON reporting_items(connection,external);
        CREATE INDEX IF NOT EXISTS reporting_items_title ON reporting_items(title,id);
        CREATE TABLE IF NOT EXISTS reporting_accounts(
            connection TEXT NOT NULL,external TEXT NOT NULL,person TEXT NOT NULL,account TEXT NOT NULL,
            PRIMARY KEY(connection,external));
        CREATE INDEX IF NOT EXISTS reporting_accounts_person ON reporting_accounts(person,account);
        CREATE TABLE IF NOT EXISTS reporting_titles(
            id TEXT PRIMARY KEY,json TEXT NOT NULL,name TEXT NOT NULL,search TEXT NOT NULL,kind TEXT NOT NULL,
            year INTEGER,added REAL,size INTEGER,partial_overlap INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_titles_name ON reporting_titles(name,id);
        CREATE INDEX IF NOT EXISTS reporting_titles_kind_name ON reporting_titles(kind,name,id);
        CREATE INDEX IF NOT EXISTS reporting_titles_added ON reporting_titles(added,id);
        CREATE INDEX IF NOT EXISTS reporting_titles_size ON reporting_titles(size,id);
        CREATE TABLE IF NOT EXISTS reporting_posters(key TEXT NOT NULL,title TEXT NOT NULL,PRIMARY KEY(key,title));
        CREATE INDEX IF NOT EXISTS reporting_posters_title ON reporting_posters(title,key);
        CREATE INDEX IF NOT EXISTS reporting_avatar_key ON documents(json_extract(json,'$.avatarImage.key')) WHERE type='ExternalUser';
        CREATE TABLE IF NOT EXISTS reporting_assets(title TEXT NOT NULL,asset TEXT NOT NULL,PRIMARY KEY(title,asset));
        CREATE INDEX IF NOT EXISTS reporting_assets_shared ON reporting_assets(asset,title);
        CREATE TABLE IF NOT EXISTS reporting_protections(title TEXT NOT NULL,rule TEXT NOT NULL,PRIMARY KEY(title,rule));
        CREATE INDEX IF NOT EXISTS reporting_protections_rule ON reporting_protections(rule,title);
        CREATE TABLE IF NOT EXISTS reporting_events(
            id TEXT PRIMARY KEY,server TEXT NOT NULL,item TEXT NOT NULL,connection TEXT NOT NULL,person TEXT,title TEXT,
            started REAL NOT NULL,day INTEGER NOT NULL,evidence TEXT NOT NULL,qualified INTEGER NOT NULL,
            title_qualified INTEGER NOT NULL,completions INTEGER NOT NULL,known REAL,runtime REAL,activity REAL,missing INTEGER NOT NULL,
            json TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_events_partition ON reporting_events(server,item);
        CREATE INDEX IF NOT EXISTS reporting_events_day ON reporting_events(day,started,person,title);
        CREATE INDEX IF NOT EXISTS reporting_events_person ON reporting_events(person,started DESC,id);
        CREATE INDEX IF NOT EXISTS reporting_events_person_title ON reporting_events(person,title,started DESC,id);
        CREATE INDEX IF NOT EXISTS reporting_events_person_item ON reporting_events(person,server,item,started DESC,id);
        CREATE INDEX IF NOT EXISTS reporting_events_title ON reporting_events(title,started DESC,id);
        CREATE INDEX IF NOT EXISTS reporting_events_provider ON reporting_events(connection,server,started);
        CREATE INDEX IF NOT EXISTS reporting_events_measured ON reporting_events(title,started)
            WHERE json_extract(json,'$.activeSeconds') IS NOT NULL;
        CREATE TABLE IF NOT EXISTS reporting_history(server TEXT NOT NULL,item TEXT NOT NULL,title TEXT,last REAL,PRIMARY KEY(server,item));
        CREATE INDEX IF NOT EXISTS reporting_history_title ON reporting_history(title,last);
        CREATE TABLE IF NOT EXISTS reporting_history_people(server TEXT NOT NULL,item TEXT NOT NULL,person TEXT NOT NULL,title TEXT,last REAL,PRIMARY KEY(server,item,person));
        CREATE INDEX IF NOT EXISTS reporting_history_people_title ON reporting_history_people(title,person,last);
        CREATE TABLE IF NOT EXISTS reporting_daily(
            server TEXT NOT NULL,item TEXT NOT NULL,person TEXT NOT NULL,title TEXT NOT NULL,day INTEGER NOT NULL,
            records INTEGER NOT NULL,plays INTEGER NOT NULL,title_plays INTEGER NOT NULL,native INTEGER NOT NULL,completions INTEGER NOT NULL,
            known REAL,known_n INTEGER NOT NULL,runtime REAL,runtime_n INTEGER NOT NULL,activity REAL,activity_n INTEGER NOT NULL,
            missing INTEGER NOT NULL,last REAL NOT NULL,
            PRIMARY KEY(server,item,person,title,day));
        CREATE INDEX IF NOT EXISTS reporting_daily_person ON reporting_daily(person,day,title,server);
        CREATE INDEX IF NOT EXISTS reporting_daily_title ON reporting_daily(title,day,person,server);
        CREATE INDEX IF NOT EXISTS reporting_daily_day ON reporting_daily(day,person,title,server);
        CREATE TABLE IF NOT EXISTS reporting_totals AS SELECT * FROM reporting_daily WHERE 0;
        CREATE UNIQUE INDEX IF NOT EXISTS reporting_totals_key ON reporting_totals(server,item,person,title);
        CREATE INDEX IF NOT EXISTS reporting_totals_person ON reporting_totals(person,title,server);
        CREATE INDEX IF NOT EXISTS reporting_totals_title ON reporting_totals(title,person,server);
        CREATE TABLE IF NOT EXISTS reporting_counters(
            id TEXT PRIMARY KEY,connection TEXT NOT NULL,person TEXT,title TEXT,plays INTEGER NOT NULL,last REAL,resume INTEGER NOT NULL,enabled INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_counters_title ON reporting_counters(title,person);
        CREATE INDEX IF NOT EXISTS reporting_counters_person ON reporting_counters(person,title) WHERE plays>0;
        CREATE TABLE IF NOT EXISTS reporting_people(id TEXT PRIMARY KEY,json TEXT NOT NULL,name TEXT NOT NULL,search TEXT NOT NULL,visible INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_people_name ON reporting_people(visible,name,id);
        CREATE TABLE IF NOT EXISTS reporting_uncertain(item TEXT NOT NULL,batch TEXT NOT NULL,PRIMARY KEY(item,batch));
        CREATE INDEX IF NOT EXISTS reporting_uncertain_batch ON reporting_uncertain(batch,item);
        CREATE TABLE IF NOT EXISTS reporting_state(id INTEGER PRIMARY KEY CHECK(id=1),version INTEGER NOT NULL);
        """ + ReportingTvSchema.Sql;

    // Source precedence is applied before the reporting period, exactly as in AnalyticsService.SelectEvents.
    internal const string SelectedPartition = """
        WITH enabled AS (
          SELECT id,json FROM documents WHERE type='Connection' AND json_extract(json,'$.enabled')=1
        ), authority AS (
          SELECT id,json FROM enabled WHERE (id=$server OR json_extract(json,'$.mediaServerConnectionId')=$server)
          AND json_extract(json,'$.detailedHistoryFrom') IS NOT NULL AND json_extract(json,'$.lastSuccessfulSync') IS NOT NULL
          ORDER BY CASE json_extract(json,'$.kind') WHEN 'tautulli' THEN 0 ELSE 1 END,id LIMIT 1
        ), rejected AS (
          SELECT 1 FROM documents WHERE type='PlayEvent' AND json_extract(json,'$.connectionId')=(SELECT id FROM authority)
            AND json_extract(json,'$.mediaServerConnectionId')=$server AND json_extract(json,'$.externalItemId')=$item
            AND json_extract(json,'$.contentIdentityMismatch')=1 LIMIT 1
        ), raw AS MATERIALIZED (
          SELECT d.id,d.json,json_extract(d.json,'$.connectionId') connection,json_extract(d.json,'$.externalUserId') user,
            coalesce(a.person,json_extract(d.json,'$.connectionId')||':'||json_extract(d.json,'$.externalUserId')) viewer,
            json_extract(d.json,'$.evidence') evidence,json_extract(d.json,'$.activeSeconds') active,
            julianday(json_extract(d.json,'$.startedAt')) started,
            julianday(json_extract(d.json,'$.endedAt')) ended,
            coalesce(julianday(json_extract(d.json,'$.endedAt')),
              julianday(json_extract(d.json,'$.startedAt'))+coalesce(json_extract(d.json,'$.activeSeconds'),0)/86400.0) overlap_end
          FROM documents d JOIN enabled c ON c.id=json_extract(d.json,'$.connectionId')
          JOIN enabled s ON s.id=$server
          LEFT JOIN reporting_accounts a ON a.connection=json_extract(d.json,'$.connectionId') AND a.external=json_extract(d.json,'$.externalUserId')
          WHERE d.type='PlayEvent' AND json_extract(d.json,'$.mediaServerConnectionId')=$server AND json_extract(d.json,'$.externalItemId')=$item
            AND coalesce(json_extract(d.json,'$.contentIdentityMismatch'),0)=0
        ), rich AS MATERIALIZED (
          SELECT * FROM raw WHERE evidence='detailedSession' AND (NOT EXISTS(SELECT 1 FROM authority) OR connection=(SELECT id FROM authority))
        ), observed AS MATERIALIZED (
          SELECT o.* FROM raw o WHERE o.evidence='observedSession' AND
            ($jellyfin OR NOT EXISTS(SELECT 1 FROM authority) OR EXISTS(SELECT 1 FROM rejected) OR json_extract(o.json,'$.finalized')=0 OR
             o.started<julianday((SELECT json_extract(json,'$.detailedHistoryFrom') FROM authority)) OR
             coalesce(o.ended,o.started)>julianday((SELECT json_extract(json,'$.lastSuccessfulSync') FROM authority)))
          AND NOT EXISTS(SELECT 1 FROM rich r WHERE (NOT $jellyfin OR r.active>=0) AND
            (r.user=o.user OR (NOT $jellyfin AND r.viewer=o.viewer)) AND o.started<=r.overlap_end+90.0/86400 AND r.started<=o.overlap_end+90.0/86400)
        ), native AS (
          SELECT n.* FROM raw n WHERE n.evidence='nativeHistory'
          AND NOT EXISTS(SELECT 1 FROM rich r WHERE (NOT $jellyfin OR r.active>=0) AND
            (r.user=n.user OR (NOT $jellyfin AND r.viewer=n.viewer)) AND
            n.started<=r.overlap_end+90.0/86400 AND r.started<=n.overlap_end+90.0/86400)
          AND NOT EXISTS(SELECT 1 FROM observed o WHERE (NOT $jellyfin OR o.active>=0) AND
            (o.user=n.user OR (NOT $jellyfin AND o.viewer=n.viewer)) AND n.started<=o.overlap_end+90.0/86400 AND o.started<=n.overlap_end+90.0/86400)
        ), ranked AS (
          SELECT *,row_number() OVER(PARTITION BY user,coalesce(json_extract(json,'$.sessionGroupId'),json_extract(json,'$.externalEventId')),evidence
            ORDER BY coalesce(active,-1) DESC,ended DESC,id) rank
          FROM (SELECT * FROM rich UNION ALL SELECT * FROM observed UNION ALL SELECT * FROM native)
        ) SELECT id,json FROM ranked WHERE rank=1 ORDER BY id
        """;
}
