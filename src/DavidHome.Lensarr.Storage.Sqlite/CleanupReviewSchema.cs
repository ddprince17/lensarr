namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Dedicated durable preparation metadata and immutable bounded result rows; never execution authority by itself.</summary>
internal static class CleanupReviewSchema
{
    internal const string Sql = """
        CREATE TABLE IF NOT EXISTS cleanup_review_evidence(
          id INTEGER PRIMARY KEY CHECK(id=1),generation INTEGER NOT NULL CHECK(generation>=1));
        INSERT OR IGNORE INTO cleanup_review_evidence(id,generation) VALUES(1,1);
        CREATE TRIGGER IF NOT EXISTS cleanup_review_evidence_insert AFTER INSERT ON documents
          WHEN NEW.type NOT IN ('AuditEntry','CleanupExecutionReview')
          BEGIN UPDATE cleanup_review_evidence SET generation=generation+1 WHERE id=1; END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_evidence_update AFTER UPDATE ON documents
          WHEN (OLD.type NOT IN ('AuditEntry','CleanupExecutionReview') OR NEW.type NOT IN ('AuditEntry','CleanupExecutionReview'))
            AND (OLD.json IS NOT NEW.json OR OLD.type IS NOT NEW.type OR OLD.id IS NOT NEW.id)
          BEGIN UPDATE cleanup_review_evidence SET generation=generation+1 WHERE id=1; END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_evidence_delete AFTER DELETE ON documents
          WHEN OLD.type NOT IN ('AuditEntry','CleanupExecutionReview')
          BEGIN UPDATE cleanup_review_evidence SET generation=generation+1 WHERE id=1; END;
        CREATE TABLE IF NOT EXISTS cleanup_review_catchup(
          id INTEGER PRIMARY KEY CHECK(id=1),version INTEGER NOT NULL CHECK(version=1),done INTEGER NOT NULL DEFAULT 0,
          cursor_phase TEXT,cursor_deadline REAL,cursor_id TEXT,high_phase TEXT,high_deadline REAL,high_id TEXT);
        INSERT OR IGNORE INTO cleanup_review_catchup(id,version,done) VALUES(1,1,0);
        CREATE TABLE IF NOT EXISTS cleanup_review_config(id INTEGER PRIMARY KEY CHECK(id=1),lead_hours INTEGER NOT NULL CHECK(lead_hours BETWEEN 1 AND 168));
        INSERT OR IGNORE INTO cleanup_review_config(id,lead_hours) VALUES(1,4);
        CREATE TABLE IF NOT EXISTS cleanup_review_jobs(
          batch TEXT PRIMARY KEY,revision INTEGER NOT NULL,generation INTEGER NOT NULL CHECK(generation>0),
          status TEXT NOT NULL,phase TEXT NOT NULL,eligible_at REAL NOT NULL,requested_at REAL NOT NULL,
          deadline REAL NOT NULL,deadline_stamp TEXT NOT NULL DEFAULT '',owner TEXT,lease_until REAL,attempts INTEGER NOT NULL DEFAULT 0,
          error TEXT,ready_requested INTEGER NOT NULL DEFAULT 0 CHECK(ready_requested IN (0,1)));
        CREATE INDEX IF NOT EXISTS cleanup_review_due ON cleanup_review_jobs(status,eligible_at,batch);
        CREATE INDEX IF NOT EXISTS cleanup_review_recovery ON cleanup_review_jobs(status,lease_until,batch);
        CREATE INDEX IF NOT EXISTS cleanup_review_waiting ON documents(
          json_extract(json,'$.status'),julianday(json_extract(json,'$.deleteAfter')),id)
          WHERE type='CleanupBatch';
        CREATE TRIGGER IF NOT EXISTS cleanup_review_schedule_insert AFTER INSERT ON documents
          WHEN NEW.type='CleanupBatch' AND json_extract(NEW.json,'$.status') IN ('waiting','ready')
            AND json_extract(NEW.json,'$.noticesCompletedAt') IS NOT NULL AND json_extract(NEW.json,'$.deleteAfter') IS NOT NULL
            AND json_extract(NEW.json,'$.cancellationRequestedAt') IS NULL
          BEGIN
            INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline,deadline_stamp,ready_requested)
            VALUES(NEW.id,json_extract(NEW.json,'$.revision'),1,
              CASE WHEN json_extract(NEW.json,'$.status')='ready' THEN 'queued' ELSE 'scheduled' END,
              'scheduled',
              CASE WHEN json_extract(NEW.json,'$.status')='ready' THEN julianday(json_extract(NEW.json,'$.deleteAfter'))
                ELSE max(julianday(json_extract(NEW.json,'$.noticesCompletedAt')),
                  julianday(json_extract(NEW.json,'$.deleteAfter'))-(SELECT lead_hours/24.0 FROM cleanup_review_config WHERE id=1)) END,
              coalesce(julianday(json_extract(NEW.json,'$.readyAt')),julianday(json_extract(NEW.json,'$.noticesCompletedAt'))),
              julianday(json_extract(NEW.json,'$.deleteAfter')),json_extract(NEW.json,'$.deleteAfter'),
              json_extract(NEW.json,'$.status')='ready')
            ON CONFLICT(batch) DO UPDATE SET revision=excluded.revision,generation=cleanup_review_jobs.generation+1,
              status=excluded.status,phase=excluded.phase,eligible_at=excluded.eligible_at,requested_at=excluded.requested_at,
              deadline=excluded.deadline,deadline_stamp=excluded.deadline_stamp,ready_requested=excluded.ready_requested,
              owner=NULL,lease_until=NULL,attempts=0,error=NULL;
          END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_schedule_update AFTER UPDATE ON documents
          WHEN NEW.type='CleanupBatch' AND json_extract(NEW.json,'$.status') IN ('waiting','ready')
            AND json_extract(NEW.json,'$.noticesCompletedAt') IS NOT NULL AND json_extract(NEW.json,'$.deleteAfter') IS NOT NULL
            AND json_extract(NEW.json,'$.cancellationRequestedAt') IS NULL AND (json_extract(OLD.json,'$.status') IS NOT json_extract(NEW.json,'$.status')
            OR json_extract(OLD.json,'$.revision') IS NOT json_extract(NEW.json,'$.revision')
            OR json_extract(OLD.json,'$.deleteAfter') IS NOT json_extract(NEW.json,'$.deleteAfter')
            OR json_extract(OLD.json,'$.noticesCompletedAt') IS NOT json_extract(NEW.json,'$.noticesCompletedAt'))
          BEGIN
            INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline,deadline_stamp,ready_requested)
            VALUES(NEW.id,json_extract(NEW.json,'$.revision'),1,
              CASE WHEN json_extract(NEW.json,'$.status')='ready' THEN 'queued' ELSE 'scheduled' END,
              'scheduled',
              CASE WHEN json_extract(NEW.json,'$.status')='ready' THEN julianday(json_extract(NEW.json,'$.deleteAfter'))
                ELSE max(julianday(json_extract(NEW.json,'$.noticesCompletedAt')),
                  julianday(json_extract(NEW.json,'$.deleteAfter'))-(SELECT lead_hours/24.0 FROM cleanup_review_config WHERE id=1)) END,
              coalesce(julianday(json_extract(NEW.json,'$.readyAt')),julianday(json_extract(NEW.json,'$.noticesCompletedAt'))),
              julianday(json_extract(NEW.json,'$.deleteAfter')),json_extract(NEW.json,'$.deleteAfter'),
              json_extract(NEW.json,'$.status')='ready')
            ON CONFLICT(batch) DO UPDATE SET revision=excluded.revision,generation=cleanup_review_jobs.generation+1,
              status=excluded.status,phase=excluded.phase,eligible_at=excluded.eligible_at,requested_at=excluded.requested_at,
              deadline=excluded.deadline,deadline_stamp=excluded.deadline_stamp,ready_requested=excluded.ready_requested,
              owner=NULL,lease_until=NULL,attempts=0,error=NULL;
          END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_cancel_insert AFTER INSERT ON documents
          WHEN NEW.type='CleanupCancellation' OR NEW.type='CleanupBatch' AND
            (json_extract(NEW.json,'$.status') NOT IN ('waiting','ready') OR json_extract(NEW.json,'$.cancellationRequestedAt') IS NOT NULL)
          BEGIN UPDATE cleanup_review_jobs SET status='cancelled',phase='planChanged',generation=generation+1,owner=NULL,lease_until=NULL
            WHERE batch=NEW.id AND status<>'cancelled' AND
              (NEW.type='CleanupBatch' OR revision=json_extract(NEW.json,'$.revision')); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_cancel_update AFTER UPDATE ON documents
          WHEN NEW.type='CleanupCancellation' OR NEW.type='CleanupBatch' AND
            (json_extract(NEW.json,'$.status') NOT IN ('waiting','ready') OR json_extract(NEW.json,'$.cancellationRequestedAt') IS NOT NULL)
          BEGIN UPDATE cleanup_review_jobs SET status='cancelled',phase='planChanged',generation=generation+1,owner=NULL,lease_until=NULL
            WHERE batch=NEW.id AND status<>'cancelled' AND
              (NEW.type='CleanupBatch' OR revision=json_extract(NEW.json,'$.revision')); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_plan_deleted AFTER DELETE ON documents WHEN OLD.type='CleanupBatch'
          BEGIN UPDATE cleanup_review_jobs SET status='cancelled',phase='planUnavailable',generation=generation+1,owner=NULL,lease_until=NULL
            WHERE batch=OLD.id AND status<>'cancelled'; END;
        CREATE TABLE IF NOT EXISTS cleanup_review_results(
          id TEXT PRIMARY KEY,batch TEXT NOT NULL,revision INTEGER NOT NULL,generation INTEGER NOT NULL,
          evidence_generation INTEGER NOT NULL,checked_at REAL NOT NULL,expires_at REAL NOT NULL,
          valid_until REAL NOT NULL,provisional INTEGER NOT NULL CHECK(provisional IN (0,1)),
          manifest_hash TEXT NOT NULL,total_count INTEGER NOT NULL,eligible_count INTEGER NOT NULL,
          consumed_at REAL,UNIQUE(batch,generation));
        CREATE INDEX IF NOT EXISTS cleanup_review_results_latest ON cleanup_review_results(batch,generation DESC);
        CREATE TABLE IF NOT EXISTS cleanup_review_items(
          review TEXT NOT NULL,position INTEGER NOT NULL,item_key TEXT NOT NULL,json TEXT NOT NULL CHECK(json_valid(json)),
          PRIMARY KEY(review,position),UNIQUE(review,item_key));
        CREATE TABLE IF NOT EXISTS cleanup_review_actions(
          review TEXT NOT NULL,item_position INTEGER NOT NULL,position INTEGER NOT NULL,json TEXT NOT NULL CHECK(json_valid(json)),
          PRIMARY KEY(review,item_position,position));
        CREATE TABLE IF NOT EXISTS cleanup_review_episode_labels(
          review TEXT NOT NULL,item_position INTEGER NOT NULL,position INTEGER NOT NULL,label TEXT NOT NULL,
          PRIMARY KEY(review,item_position,position));
        CREATE TABLE IF NOT EXISTS cleanup_review_action_members(
          review TEXT NOT NULL,item_position INTEGER NOT NULL,action_position INTEGER NOT NULL,
          kind TEXT NOT NULL CHECK(kind IN ('affected','monitoringSource','monitoringEpisode')),
          position INTEGER NOT NULL,json TEXT NOT NULL CHECK(json_valid(json)),
          PRIMARY KEY(review,item_position,action_position,kind,position));
        CREATE TABLE IF NOT EXISTS cleanup_review_files(
          review TEXT NOT NULL,item_position INTEGER NOT NULL,action_position INTEGER NOT NULL,
          position INTEGER NOT NULL,json TEXT NOT NULL CHECK(json_valid(json)),
          PRIMARY KEY(review,item_position,action_position,position));
        CREATE TRIGGER IF NOT EXISTS cleanup_review_items_update BEFORE UPDATE ON cleanup_review_items
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_items_delete BEFORE DELETE ON cleanup_review_items
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_actions_update BEFORE UPDATE ON cleanup_review_actions
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_actions_delete BEFORE DELETE ON cleanup_review_actions
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_files_update BEFORE UPDATE ON cleanup_review_files
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_files_delete BEFORE DELETE ON cleanup_review_files
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_episode_labels_update BEFORE UPDATE ON cleanup_review_episode_labels
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_episode_labels_delete BEFORE DELETE ON cleanup_review_episode_labels
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_action_members_update BEFORE UPDATE ON cleanup_review_action_members
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_action_members_delete BEFORE DELETE ON cleanup_review_action_members
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review rows are immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_results_update BEFORE UPDATE ON cleanup_review_results
          WHEN OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR
            OLD.id IS NOT NEW.id OR OLD.batch IS NOT NEW.batch OR OLD.revision IS NOT NEW.revision OR OLD.generation IS NOT NEW.generation OR OLD.evidence_generation IS NOT NEW.evidence_generation OR OLD.checked_at IS NOT NEW.checked_at OR OLD.expires_at IS NOT NEW.expires_at OR OLD.valid_until IS NOT NEW.valid_until OR OLD.provisional IS NOT NEW.provisional OR OLD.manifest_hash IS NOT NEW.manifest_hash OR OLD.total_count IS NOT NEW.total_count OR OLD.eligible_count IS NOT NEW.eligible_count
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review metadata is immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_results_delete BEFORE DELETE ON cleanup_review_results
          BEGIN SELECT RAISE(ABORT,'Captured cleanup review metadata is immutable.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_items_insert BEFORE INSERT ON cleanup_review_items
          WHEN NOT EXISTS(SELECT 1 FROM cleanup_review_results r JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=NEW.review AND r.revision=j.revision AND r.generation=j.generation AND r.consumed_at IS NULL
              AND j.status='running' AND j.owner IS NOT NULL)
          BEGIN SELECT RAISE(ABORT,'A sealed cleanup review cannot receive additional rows.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_actions_insert BEFORE INSERT ON cleanup_review_actions
          WHEN NOT EXISTS(SELECT 1 FROM cleanup_review_results r JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=NEW.review AND r.revision=j.revision AND r.generation=j.generation AND r.consumed_at IS NULL
              AND j.status='running' AND j.owner IS NOT NULL)
          BEGIN SELECT RAISE(ABORT,'A sealed cleanup review cannot receive additional rows.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_files_insert BEFORE INSERT ON cleanup_review_files
          WHEN NOT EXISTS(SELECT 1 FROM cleanup_review_results r JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=NEW.review AND r.revision=j.revision AND r.generation=j.generation AND r.consumed_at IS NULL
              AND j.status='running' AND j.owner IS NOT NULL)
          BEGIN SELECT RAISE(ABORT,'A sealed cleanup review cannot receive additional rows.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_episode_labels_insert BEFORE INSERT ON cleanup_review_episode_labels
          WHEN NOT EXISTS(SELECT 1 FROM cleanup_review_results r JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=NEW.review AND r.revision=j.revision AND r.generation=j.generation AND r.consumed_at IS NULL
              AND j.status='running' AND j.owner IS NOT NULL)
          BEGIN SELECT RAISE(ABORT,'A sealed cleanup review cannot receive additional rows.'); END;
        CREATE TRIGGER IF NOT EXISTS cleanup_review_action_members_insert BEFORE INSERT ON cleanup_review_action_members
          WHEN NOT EXISTS(SELECT 1 FROM cleanup_review_results r JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=NEW.review AND r.revision=j.revision AND r.generation=j.generation AND r.consumed_at IS NULL
              AND j.status='running' AND j.owner IS NOT NULL)
          BEGIN SELECT RAISE(ABORT,'A sealed cleanup review cannot receive additional rows.'); END;
        """;
}
