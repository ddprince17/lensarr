namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed structural vetoes evaluated before cleanup seek, limit and counts.</summary>
internal static class ReportingCleanupReadiness
{
    internal static string Cte => ForNodes("1=1");

    internal static string ForNodes(string nodes) => $"""
        inventory_members AS MATERIALIZED (
          SELECT m.node,m.root,m.kind,m.id,m.connection,m.external,m.library,i.parent,i.season,i.episode,i.verified,i.files
          FROM policy_members m LEFT JOIN reporting_cleanup_inventory_sources i ON i.root=m.root AND i.id=m.id
          WHERE m.node IN (SELECT n.id FROM policy_catalog n WHERE {nodes}
          )
        ), inventory_assets AS MATERIALIZED (
          SELECT m.node,f.* FROM inventory_members m CROSS JOIN reporting_cleanup_inventory_files f
          WHERE f.root=m.root AND f.source=m.id
        ), inventory_parents AS MATERIALIZED (
          SELECT n.id node,p.* FROM policy_catalog n CROSS JOIN reporting_cleanup_inventory_sources p
          WHERE ({nodes}
          ) AND p.root=n.root AND p.kind IN ('series','movie') AND ($libraries='[]' OR p.library IN (SELECT value FROM json_each($libraries)))
        ), inventory_editions AS MATERIALIZED (
          SELECT DISTINCT f.node,CASE WHEN n.level=0 AND n.kind='series' THEN p.id ELSE m.id END owner,f.asset
          FROM inventory_assets f JOIN inventory_members m ON m.node=f.node AND m.id=f.source
          JOIN policy_catalog n ON n.id=f.node
          LEFT JOIN inventory_parents p ON p.node=f.node AND p.connection=m.connection AND p.external=m.parent AND p.library=m.library
        ), inventory_flags AS (
          SELECT n.id,
            CASE WHEN NOT EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id)
              OR EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id AND (m.files IS NULL OR m.files=0))
              OR NOT EXISTS(SELECT 1 FROM inventory_parents p WHERE p.node=n.id)
              OR n.kind<>'movie' AND EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id AND NOT EXISTS(
                SELECT 1 FROM inventory_parents p WHERE p.node=n.id AND p.connection=m.connection
                  AND p.external=m.parent AND p.library=m.library)) THEN 1 ELSE 0 END
            | CASE WHEN n.level>0 AND (EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id AND m.verified=0)
              OR EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id
                GROUP BY m.connection,m.parent,m.season,m.episode HAVING count(*)>1)) THEN 2 ELSE 0 END
            | CASE WHEN NOT EXISTS(SELECT 1 FROM inventory_assets f WHERE f.node=n.id)
              OR EXISTS(SELECT 1 FROM inventory_assets f WHERE f.node=n.id AND f.asset LIKE 'unknown:%')
              OR (SELECT count(DISTINCT m.connection) FROM inventory_members m WHERE m.node=n.id)>1
                AND EXISTS(SELECT 1 FROM inventory_assets f WHERE f.node=n.id AND f.mapped=0)
              OR EXISTS(SELECT 1 FROM inventory_assets f WHERE f.node=n.id GROUP BY f.asset HAVING count(DISTINCT f.size)>1)
              THEN 4 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM inventory_assets f JOIN reporting_cleanup_inventory_files other
                ON other.root=f.root AND other.asset=f.asset WHERE f.node=n.id
                AND NOT EXISTS(SELECT 1 FROM inventory_members m WHERE m.node=n.id AND m.id=other.source)) THEN 8 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM inventory_assets f JOIN reporting_assets other
                ON other.asset IN (f.asset,f.reference) WHERE f.node=n.id AND other.title<>n.root) THEN 16 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM inventory_parents p,json_each(p.json,'$.providerIds') identity WHERE p.node=n.id
                AND trim(coalesce(identity.value,''))<>'' GROUP BY lower(identity.key)
                HAVING count(DISTINCT lower(identity.value))>1) THEN 32 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM inventory_editions a JOIN inventory_editions b
                ON b.node=a.node AND b.asset=a.asset AND b.owner<>a.owner WHERE a.node=n.id
                AND EXISTS(SELECT 1 FROM inventory_editions extra WHERE extra.node=a.node AND extra.owner=a.owner
                  AND NOT EXISTS(SELECT 1 FROM inventory_editions same WHERE same.node=b.node AND same.owner=b.owner
                    AND same.asset=extra.asset))) THEN 64 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM inventory_members m LEFT JOIN reporting_cleanup_connections c ON c.id=m.connection
                WHERE m.node=n.id AND (c.id IS NULL OR c.enabled=0 OR c.deletion=0 OR c.error<>0 OR c.synced IS NULL
                  OR c.synced < tv_now()-max((SELECT minutes*2 FROM reporting_cleanup_settings WHERE id=1),120)/1440.0)) THEN 128 ELSE 0 END
            | CASE WHEN n.level>0 AND EXISTS(SELECT 1 FROM inventory_parents p LEFT JOIN reporting_cleanup_connections c ON c.id=p.connection
                WHERE p.node=n.id AND trim(coalesce(c.identity,''))='') THEN 256 ELSE 0 END
            flags,
            (SELECT count(*) FROM inventory_members m WHERE m.node=n.id) copies
          FROM policy_catalog n WHERE {nodes}
        )
        """;

    internal static string[] Reasons(long flags)
    {
        var reasons = new List<string>();
        if ((flags & 1) != 0)
        {
            reasons.Add("Complete source, parent/library and file inventory is required before this scope can be selected.");
        }
        if ((flags & 2) != 0)
        {
            reasons.Add("The episode item, numbering or complete file ownership cannot be verified for selective deletion.");
        }
        if ((flags & 4) != 0)
        {
            reasons.Add("File identity is unverified or inconsistent; review shared-media links or storage mappings.");
        }
        if ((flags & 8) != 0)
        {
            reasons.Add("Selected files are also used by unselected episodes or copies. Choose a complete safe scope.");
        }
        if ((flags & 16) != 0)
        {
            reasons.Add("Files are also referenced by another title.");
        }
        if ((flags & 32) != 0)
        {
            reasons.Add("Provider identities disagree across source copies.");
        }
        if ((flags & 64) != 0)
        {
            reasons.Add("Media-server editions partially overlap; resolve the file mapping before deleting whole items.");
        }
        if ((flags & 128) != 0)
        {
            reasons.Add("A source media server requires enabled deletion and a recent successful sync without errors.");
        }
        if ((flags & 256) != 0)
        {
            reasons.Add("The media-server identity has not been verified. Test or sync this connection before selecting episodes.");
        }
        return [.. reasons];
    }
}
