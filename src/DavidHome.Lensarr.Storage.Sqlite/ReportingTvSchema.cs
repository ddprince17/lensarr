namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvSchema
{
    internal const string Sql = """
        CREATE INDEX IF NOT EXISTS reporting_daily_scope ON reporting_daily(server,item,day);
        CREATE INDEX IF NOT EXISTS reporting_events_scope ON reporting_events(server,item,day,started);
        CREATE TABLE IF NOT EXISTS reporting_tv_state(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,ready INTEGER NOT NULL);
        INSERT OR IGNORE INTO reporting_tv_state(id,revision,ready) VALUES(1,0,0);
        CREATE TABLE IF NOT EXISTS reporting_tv_sources(
          id TEXT PRIMARY KEY,root TEXT NOT NULL,connection TEXT NOT NULL,external TEXT NOT NULL,library TEXT NOT NULL,
          season INTEGER NOT NULL,episode INTEGER NOT NULL,member TEXT NOT NULL,json TEXT NOT NULL,
          recorded INTEGER NOT NULL DEFAULT 0,last REAL NOT NULL DEFAULT -1e100,provider INTEGER,resume INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS reporting_tv_sources_root ON reporting_tv_sources(root,season,episode,member,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_sources_external ON reporting_tv_sources(connection,external);
        CREATE TABLE IF NOT EXISTS reporting_tv_nodes(
          id TEXT PRIMARY KEY,root TEXT NOT NULL,kind TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
          member TEXT NOT NULL,name TEXT NOT NULL,root_name TEXT NOT NULL,search TEXT NOT NULL,json TEXT NOT NULL,
          episodes INTEGER NOT NULL,copies INTEGER NOT NULL,known INTEGER NOT NULL,
          recorded INTEGER NOT NULL DEFAULT 0,last REAL NOT NULL DEFAULT -1e100);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_title ON reporting_tv_nodes(kind,root_name,root,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_root ON reporting_tv_nodes(root,kind,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_root_recent ON reporting_tv_nodes(root,kind,last DESC,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_root_most ON reporting_tv_nodes(root,kind,recorded DESC,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_root_least ON reporting_tv_nodes(root,kind,recorded,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_season ON reporting_tv_nodes(kind,season,root_name,root,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_recent ON reporting_tv_nodes(kind,last DESC,root_name,root,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_most ON reporting_tv_nodes(kind,recorded DESC,root_name,root,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_nodes_least ON reporting_tv_nodes(kind,recorded,root_name,root,season,episode,id);
        CREATE TABLE IF NOT EXISTS reporting_tv_members(node TEXT NOT NULL,source TEXT NOT NULL,PRIMARY KEY(node,source));
        CREATE INDEX IF NOT EXISTS reporting_tv_members_source ON reporting_tv_members(source,node);
        CREATE TABLE IF NOT EXISTS reporting_tv_files(
          root TEXT NOT NULL,source TEXT NOT NULL,file_index INTEGER NOT NULL,path TEXT NOT NULL,asset TEXT NOT NULL,size INTEGER,
          PRIMARY KEY(source,file_index));
        CREATE INDEX IF NOT EXISTS reporting_tv_files_path ON reporting_tv_files(root,path,source);
        CREATE INDEX IF NOT EXISTS reporting_tv_files_root ON reporting_tv_files(root,source);
        CREATE TABLE IF NOT EXISTS reporting_tv_counts(kind TEXT NOT NULL,season INTEGER NOT NULL,total INTEGER NOT NULL,PRIMARY KEY(kind,season));
        CREATE VIRTUAL TABLE IF NOT EXISTS reporting_tv_search USING fts5(search,tokenize='trigram');
        CREATE TRIGGER IF NOT EXISTS reporting_tv_search_insert AFTER INSERT ON reporting_tv_nodes BEGIN
          INSERT INTO reporting_tv_search(rowid,search) VALUES(new.rowid,new.search);
          INSERT INTO reporting_tv_counts(kind,season,total) VALUES(new.kind,new.season,1)
            ON CONFLICT(kind,season) DO UPDATE SET total=total+1;
        END;
        CREATE TRIGGER IF NOT EXISTS reporting_tv_search_delete AFTER DELETE ON reporting_tv_nodes BEGIN
          DELETE FROM reporting_tv_search WHERE rowid=old.rowid;
          UPDATE reporting_tv_counts SET total=total-1 WHERE kind=old.kind AND season=old.season;
          DELETE FROM reporting_tv_counts WHERE total=0;
        END;
        CREATE TRIGGER IF NOT EXISTS reporting_tv_search_update AFTER UPDATE OF search ON reporting_tv_nodes BEGIN
          DELETE FROM reporting_tv_search WHERE rowid=old.rowid;
          INSERT INTO reporting_tv_search(rowid,search) VALUES(new.rowid,new.search);
        END;
        """ + ReportingTvDiscoverySchema.Sql;
}
