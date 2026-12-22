using FluentMigrator;

namespace NzbDrone.Core.Datastore.Migration;

[Migration(83)]
public class AddSimulatedUploadSpeed : NzbDroneMigrationBase
{
    public override void Up()
    {
        if (!Schema.Table("Torrents").Column("SimulatedUploadSpeed").Exists())
        {
            Alter.Table("Torrents").AddColumn("SimulatedUploadSpeed").AsInt64().Nullable();
        }
    }

    public override void Down()
    {
    }
}
