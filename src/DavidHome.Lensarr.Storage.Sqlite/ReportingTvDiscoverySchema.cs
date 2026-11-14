namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvDiscoverySchema
{
    internal const string Sql = """
        CREATE TABLE IF NOT EXISTS reporting_cleanup_rules(id TEXT PRIMARY KEY,expires REAL);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_keeps(id TEXT PRIMARY KEY,item TEXT NOT NULL,root TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_cleanup_keeps_root ON reporting_cleanup_keeps(root,item);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_servers(id TEXT PRIMARY KEY,deletion INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_tv_files_source ON reporting_tv_files(source,file_index,asset,size);
        CREATE TABLE IF NOT EXISTS reporting_tv_discovery_state(id INTEGER PRIMARY KEY CHECK(id=1),ready INTEGER NOT NULL);
        INSERT OR IGNORE INTO reporting_tv_discovery_state(id,ready) VALUES(1,0);
        CREATE TABLE IF NOT EXISTS reporting_tv_discovery(
          id TEXT PRIMARY KEY,root TEXT NOT NULL,parent TEXT,kind TEXT NOT NULL,level INTEGER NOT NULL,
          season INTEGER NOT NULL,episode INTEGER NOT NULL,name TEXT NOT NULL,root_name TEXT NOT NULL,
          display TEXT NOT NULL,terms TEXT NOT NULL,own_terms TEXT NOT NULL,compact TEXT NOT NULL,json TEXT NOT NULL,
          episodes INTEGER NOT NULL,copies INTEGER NOT NULL,known INTEGER NOT NULL,added REAL NOT NULL,size INTEGER,
          recorded INTEGER NOT NULL DEFAULT 0,last REAL NOT NULL DEFAULT -1e100,provider INTEGER,resume INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_title ON reporting_tv_discovery(root_name,root,level,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_kind ON reporting_tv_discovery(kind,root_name,root,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_scope ON reporting_tv_discovery(root,kind,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_season ON reporting_tv_discovery(kind,season,episode,root_name,root,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_recent ON reporting_tv_discovery(last DESC,root_name,root,level,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_most ON reporting_tv_discovery(recorded DESC,root_name,root,level,season,episode,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_discovery_least ON reporting_tv_discovery(recorded,root_name,root,level,season,episode,id);
        CREATE VIRTUAL TABLE IF NOT EXISTS reporting_tv_discovery_search USING fts5(
          terms,own_terms,compact,tokenize='unicode61 remove_diacritics 2',prefix='2 3 4');
        CREATE VIRTUAL TABLE IF NOT EXISTS reporting_tv_discovery_words USING fts5vocab(reporting_tv_discovery_search,'col');
        CREATE TRIGGER IF NOT EXISTS reporting_tv_discovery_insert AFTER INSERT ON reporting_tv_discovery BEGIN
          INSERT INTO reporting_tv_discovery_search(rowid,terms,own_terms,compact) VALUES(new.rowid,new.terms,new.own_terms,new.compact);
        END;
        CREATE TRIGGER IF NOT EXISTS reporting_tv_discovery_delete AFTER DELETE ON reporting_tv_discovery BEGIN
          DELETE FROM reporting_tv_discovery_search WHERE rowid=old.rowid;
        END;
        CREATE TABLE IF NOT EXISTS reporting_tv_history_sources(id TEXT PRIMARY KEY,root TEXT NOT NULL,connection TEXT NOT NULL,external TEXT NOT NULL,library TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_tv_history_sources_root ON reporting_tv_history_sources(root,connection,external,library);
        CREATE TABLE IF NOT EXISTS reporting_tv_root_sources(id TEXT PRIMARY KEY,root TEXT NOT NULL,connection TEXT NOT NULL,external TEXT NOT NULL,library TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS reporting_tv_root_sources_root ON reporting_tv_root_sources(root,connection,external,library);
        CREATE TABLE IF NOT EXISTS reporting_tv_counter_sources(id TEXT PRIMARY KEY,connection TEXT NOT NULL,item TEXT NOT NULL,title TEXT);
        CREATE INDEX IF NOT EXISTS reporting_tv_counter_sources_item ON reporting_tv_counter_sources(connection,item,id);
        CREATE INDEX IF NOT EXISTS reporting_tv_counter_sources_title ON reporting_tv_counter_sources(title,id);
        CREATE TABLE IF NOT EXISTS reporting_tv_artwork(
          key TEXT NOT NULL,root TEXT NOT NULL,scope TEXT NOT NULL,kind TEXT NOT NULL,source TEXT NOT NULL,
          asset TEXT NOT NULL,reference TEXT NOT NULL,image TEXT,distinct_own INTEGER NOT NULL,
          PRIMARY KEY(key,scope));
        CREATE INDEX IF NOT EXISTS reporting_tv_artwork_scope ON reporting_tv_artwork(scope,kind,key);
        CREATE INDEX IF NOT EXISTS reporting_tv_artwork_root ON reporting_tv_artwork(root,scope,key);
        """ + ReportingCleanupInventory.Schema;
}
