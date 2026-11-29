using FluentMigrator;

namespace NzbDrone.Core.Datastore.Migration;

[Migration(81)]
public class BackfillPrivateSwarmFromTrackers : NzbDroneMigrationBase
{
    public override void Up()
    {
        Execute.Sql("""
UPDATE "Torrents"
SET "IsPrivate" = 1
WHERE ("IsPrivate" = 0 OR "IsPrivate" IS NULL)
  AND (
    "Id" IN (
      SELECT DISTINCT "TorrentId" FROM "TrackerEntries"
      WHERE "Url" IS NOT NULL AND (
        lower("Url") LIKE '%ssl.empirehost.me%'
        OR lower("Url") LIKE '%routing.bgp.technology%'
        OR lower("Url") LIKE '%localhost.stackoverflow.tec%'
        OR lower("Url") LIKE '%localhost.stackoverflow.tech%'
        OR lower("Url") LIKE '%iptorrents.com%'
        OR lower("Url") LIKE '%broadcasthe.net%'
        OR lower("Url") LIKE '%landof.tv%'
        OR lower("Url") LIKE '%privatehd.to%'
      )
    )
    OR (
      "TrackerUrl" IS NOT NULL AND (
        lower("TrackerUrl") LIKE '%ssl.empirehost.me%'
        OR lower("TrackerUrl") LIKE '%routing.bgp.technology%'
        OR lower("TrackerUrl") LIKE '%localhost.stackoverflow.tec%'
        OR lower("TrackerUrl") LIKE '%localhost.stackoverflow.tech%'
        OR lower("TrackerUrl") LIKE '%iptorrents.com%'
        OR lower("TrackerUrl") LIKE '%broadcasthe.net%'
        OR lower("TrackerUrl") LIKE '%landof.tv%'
        OR lower("TrackerUrl") LIKE '%privatehd.to%'
      )
    )
  );
""");
    }

    public override void Down()
    {
    }
}
