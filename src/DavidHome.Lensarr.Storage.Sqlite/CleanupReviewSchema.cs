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
        CREATE TABLE IF NOT EXISTS cleanup_review_jobs(
          batch TEXT PRIMARY KEY,revision INTEGER NOT NULL,generation INTEGER NOT NULL CHECK(generation>0),
          status TEXT NOT NULL,phase TEXT NOT NULL,eligible_at REAL NOT NULL,requested_at REAL NOT NULL,
          deadline REAL NOT NULL,owner TEXT,lease_until REAL,attempts INTEGER NOT NULL DEFAULT 0,
          error TEXT);
        CREATE INDEX IF NOT EXISTS cleanup_review_due ON cleanup_review_jobs(status,eligible_at,batch);
        CREATE INDEX IF NOT EXISTS cleanup_review_recovery ON cleanup_review_jobs(status,lease_until,batch);
        CREATE INDEX IF NOT EXISTS cleanup_review_waiting ON documents(
          json_extract(json,'$.status'),julianday(json_extract(json,'$.deleteAfter')),id)
          WHERE type='CleanupBatch';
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
        CREATE TABLE IF NOT EXISTS cleanup_review_files(
          review TEXT NOT NULL,item_position INTEGER NOT NULL,action_position INTEGER NOT NULL,
          position INTEGER NOT NULL,json TEXT NOT NULL CHECK(json_valid(json)),
          PRIMARY KEY(review,item_position,action_position,position));
        """;
}
