namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed active-plan membership and bounded resumable initial preparation.</summary>
internal static class CleanupOwnershipSchema
{
    internal const string Active = """
        json_extract(d.json,'$.status') IN ('draft','notices','waiting','ready','queued','executing')
        AND (json_extract(d.json,'$.status')='executing' OR
          json_extract(d.json,'$.cancellationRequestedAt') IS NULL AND NOT EXISTS(
            SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
              AND json_extract(c.json,'$.revision')=json_extract(d.json,'$.revision')))
        """;

    internal static string Refresh(string id) => $$"""
        DELETE FROM cleanup_plan_resources WHERE batch={{id}} AND item NOT IN (
          SELECT json_extract(t.value,'$.itemKey') FROM documents d,json_each(d.json,'$.targets') t
          JOIN cleanup_plan_scopes frozen ON frozen.batch=d.id AND frozen.item=json_extract(t.value,'$.itemKey')
            AND frozen.revision=json_extract(d.json,'$.revision') AND frozen.fingerprint=json_extract(t.value,'$.fingerprint')
          WHERE d.type='CleanupBatch' AND d.id={{id}} AND {{Active}});
        DELETE FROM cleanup_plan_scopes WHERE batch={{id}};
        INSERT INTO cleanup_plan_scopes(batch,revision,item,root,season,episode,name,libraries,fingerprint)
        SELECT d.id,json_extract(d.json,'$.revision'),json_extract(t.value,'$.itemKey'),
          CASE WHEN instr(json_extract(t.value,'$.itemKey'),'~tv~')>0
            THEN substr(json_extract(t.value,'$.itemKey'),1,instr(json_extract(t.value,'$.itemKey'),'~tv~')-1)
            ELSE json_extract(t.value,'$.itemKey') END,
          json_extract(t.value,'$.seasonNumber'),json_extract(t.value,'$.episodeNumber'),json_extract(d.json,'$.name'),coalesce(json_extract(t.value,'$.libraryIds'),'[]'),json_extract(t.value,'$.fingerprint')
        FROM documents d,json_each(d.json,'$.targets') t WHERE d.type='CleanupBatch' AND d.id={{id}} AND {{Active}};
        INSERT OR IGNORE INTO cleanup_plan_resources(kind,key,batch,item)
        SELECT desired.kind,desired.key,desired.batch,desired.item FROM (
        SELECT 'source' kind,s.value key,d.id batch,json_extract(t.value,'$.itemKey') item
          FROM documents d,json_each(d.json,'$.targets') t,json_each(t.value,'$.sourceItemIds') s
          WHERE d.type='CleanupBatch' AND d.id={{id}} AND {{Active}}
        UNION SELECT 'source',s.value,d.id,json_extract(t.value,'$.itemKey')
          FROM documents d,json_each(d.json,'$.targets') t,json_each(t.value,'$.episodeSourceItemIds') s
          WHERE d.type='CleanupBatch' AND d.id={{id}} AND {{Active}}
        UNION SELECT 'file',s.value,d.id,json_extract(t.value,'$.itemKey')
          FROM documents d,json_each(d.json,'$.targets') t,json_each(t.value,'$.assetKeys') s
          WHERE d.type='CleanupBatch' AND d.id={{id}} AND {{Active}}
        ) desired WHERE NOT EXISTS(SELECT 1 FROM cleanup_plan_resources existing
          WHERE existing.kind=desired.kind AND existing.key=desired.key AND existing.batch=desired.batch AND existing.item=desired.item);
        INSERT OR IGNORE INTO cleanup_plan_resources(kind,key,batch,item)
        SELECT DISTINCT 'file',f.reference,r.batch,r.item FROM cleanup_plan_resources r
          JOIN reporting_items i ON i.id=r.key
          JOIN reporting_cleanup_inventory_files f ON f.root=i.title AND f.source=r.key
          WHERE r.kind='source' AND r.batch={{id}} AND NOT EXISTS(
            SELECT 1 FROM cleanup_plan_resources existing WHERE existing.kind='file' AND existing.key=f.reference
              AND existing.batch=r.batch AND existing.item=r.item);
        """;

    internal static string Sql => """
        CREATE TABLE IF NOT EXISTS cleanup_plan_scopes(
          batch TEXT NOT NULL,revision INTEGER NOT NULL,item TEXT NOT NULL,root TEXT NOT NULL,
          season INTEGER,episode INTEGER,name TEXT NOT NULL,libraries TEXT NOT NULL,fingerprint TEXT NOT NULL DEFAULT '',PRIMARY KEY(batch,item));
        CREATE INDEX IF NOT EXISTS cleanup_plan_scope_seek ON cleanup_plan_scopes(root,season,episode,batch,item);
        CREATE TABLE IF NOT EXISTS cleanup_plan_resources(
          kind TEXT NOT NULL,key TEXT NOT NULL,batch TEXT NOT NULL,item TEXT NOT NULL,
          PRIMARY KEY(kind,key,batch,item));
        CREATE INDEX IF NOT EXISTS cleanup_plan_resources_batch ON cleanup_plan_resources(batch,item);
        CREATE TABLE IF NOT EXISTS cleanup_plan_index(
          id INTEGER PRIMARY KEY CHECK(id=1),version INTEGER NOT NULL,after_id TEXT NOT NULL,high_id TEXT NOT NULL,ready INTEGER NOT NULL);
        INSERT OR IGNORE INTO cleanup_plan_index
        SELECT 1,1,'',high,high='' FROM (SELECT coalesce((
          SELECT id FROM documents WHERE type='CleanupBatch' ORDER BY id DESC LIMIT 1),'') high);
        """ + "CREATE TRIGGER IF NOT EXISTS cleanup_plan_insert AFTER INSERT ON documents WHEN NEW.type='CleanupBatch' BEGIN " + Refresh("NEW.id") + " END;" +
        """
        DROP TRIGGER IF EXISTS cleanup_plan_update;
        CREATE TRIGGER cleanup_plan_update AFTER UPDATE ON documents WHEN NEW.type='CleanupBatch' AND NEW.json IS NOT OLD.json
          AND NOT (json_extract(OLD.json,'$.status') IS 'draft'
            AND coalesce(json_extract(NEW.json,'$.status'),'') IN ('notices','waiting')
            AND json_extract(OLD.json,'$.revision') IS json_extract(NEW.json,'$.revision')
            AND json_extract(OLD.json,'$.name') IS json_extract(NEW.json,'$.name')
            AND json_extract(OLD.json,'$.cancellationRequestedAt') IS json_extract(NEW.json,'$.cancellationRequestedAt')
            AND json_extract(OLD.json,'$.targets') IS json_extract(NEW.json,'$.targets'))
        BEGIN
        """ + " " + Refresh("NEW.id") + " END;" + """
        CREATE TRIGGER IF NOT EXISTS cleanup_plan_delete AFTER DELETE ON documents WHEN OLD.type='CleanupBatch'
        BEGIN DELETE FROM cleanup_plan_scopes WHERE batch=OLD.id; DELETE FROM cleanup_plan_resources WHERE batch=OLD.id; END;
        CREATE TRIGGER IF NOT EXISTS cleanup_plan_cancel_insert AFTER INSERT ON documents WHEN NEW.type='CleanupCancellation'
        BEGIN
          DELETE FROM cleanup_plan_resources WHERE batch=NEW.id AND EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=NEW.id
            AND json_extract(d.json,'$.status')<>'executing' AND json_extract(d.json,'$.revision')=json_extract(NEW.json,'$.revision'));
          DELETE FROM cleanup_plan_scopes WHERE batch=NEW.id AND EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=NEW.id
            AND json_extract(d.json,'$.status')<>'executing' AND json_extract(d.json,'$.revision')=json_extract(NEW.json,'$.revision'));
        END;
        CREATE TRIGGER IF NOT EXISTS cleanup_plan_cancel_update AFTER UPDATE ON documents WHEN NEW.type='CleanupCancellation'
        BEGIN
          DELETE FROM cleanup_plan_resources WHERE batch=NEW.id AND EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=NEW.id
            AND json_extract(d.json,'$.status')<>'executing' AND json_extract(d.json,'$.revision')=json_extract(NEW.json,'$.revision'));
          DELETE FROM cleanup_plan_scopes WHERE batch=NEW.id AND EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=NEW.id
            AND json_extract(d.json,'$.status')<>'executing' AND json_extract(d.json,'$.revision')=json_extract(NEW.json,'$.revision'));
        END;
        """ + "CREATE TRIGGER IF NOT EXISTS cleanup_plan_cancel_delete AFTER DELETE ON documents WHEN OLD.type='CleanupCancellation' BEGIN " + Refresh("OLD.id") + " END;" + """
        CREATE TRIGGER IF NOT EXISTS cleanup_plan_file_identity AFTER INSERT ON reporting_cleanup_inventory_files
        BEGIN
          INSERT OR IGNORE INTO cleanup_plan_resources(kind,key,batch,item)
          SELECT 'file',NEW.reference,r.batch,r.item FROM cleanup_plan_resources r WHERE r.kind='source' AND r.key=NEW.source
            AND NOT EXISTS(SELECT 1 FROM cleanup_plan_resources existing WHERE existing.kind='file' AND existing.key=NEW.reference
              AND existing.batch=r.batch AND existing.item=r.item);
        END;
        """;
}
