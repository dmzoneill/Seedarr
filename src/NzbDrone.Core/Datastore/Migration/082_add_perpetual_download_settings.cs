using FluentMigrator;

namespace NzbDrone.Core.Datastore.Migration;

[Migration(82)]
public class AddPerpetualDownloadSettings : NzbDroneMigrationBase
{
    public override void Up()
    {
        if (!Schema.Table("Torrents").Column("PerpetualDownload").Exists())
        {
            Alter.Table("Torrents").AddColumn("PerpetualDownload").AsBoolean().NotNullable().WithDefaultValue(false);
        }

        if (!Schema.Table("Torrents").Column("SimulatedDownloadSpeed").Exists())
        {
            Alter.Table("Torrents").AddColumn("SimulatedDownloadSpeed").AsInt64().Nullable();
        }
    }

    public override void Down()
    {
    }
}
