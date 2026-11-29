using System;
using FluentMigrator;

namespace NzbDrone.Core.Datastore.Migration;

[Migration(78)]
public class AddHnrPlugins : NzbDroneMigrationBase
{
    public override void Up()
    {
        if (!Schema.Table("HnrPluginInstances").Exists())
        {
            Create.Table("HnrPluginInstances")
                .WithColumn("Id").AsInt32().PrimaryKey().Identity()
                .WithColumn("PluginId").AsString().NotNullable()
                .WithColumn("Enabled").AsBoolean().NotNullable().WithDefaultValue(false)
                .WithColumn("Cookie").AsString(int.MaxValue).Nullable()
                .WithColumn("Username").AsString().Nullable()
                .WithColumn("Password").AsString(int.MaxValue).Nullable()
                .WithColumn("LinkedIndexerId").AsInt32().Nullable()
                .WithColumn("PollIntervalMinutes").AsInt32().NotNullable().WithDefaultValue(45)
                .WithColumn("AutoAddTorrent").AsBoolean().NotNullable().WithDefaultValue(true)
                .WithColumn("AutoDownloadPayload").AsBoolean().NotNullable().WithDefaultValue(false)
                .WithColumn("SizeCapBytes").AsInt64().NotNullable().WithDefaultValue(21474836480L)
                .WithColumn("ExtraSettingsJson").AsString(int.MaxValue).Nullable()
                .WithColumn("LastScrapedAt").AsDateTime().Nullable()
                .WithColumn("LastHealth").AsString().Nullable()
                .WithColumn("LastError").AsString(int.MaxValue).Nullable()
                .WithColumn("LastHttpStatus").AsInt32().Nullable()
                .WithColumn("LastRowCount").AsInt32().NotNullable().WithDefaultValue(0)
                .WithColumn("IncludeHtmlInDebug").AsBoolean().NotNullable().WithDefaultValue(false);

            Create.Index("IX_HnrPluginInstances_PluginId")
                .OnTable("HnrPluginInstances")
                .OnColumn("PluginId")
                .Unique();
        }

        if (!Schema.Table("HnrObligations").Exists())
        {
            Create.Table("HnrObligations")
                .WithColumn("Id").AsInt32().PrimaryKey().Identity()
                .WithColumn("TorrentId").AsInt32().Nullable()
                .WithColumn("PluginId").AsString().NotNullable()
                .WithColumn("TrackerHost").AsString().Nullable()
                .WithColumn("ExternalId").AsString().Nullable()
                .WithColumn("Name").AsString(int.MaxValue).Nullable()
                .WithColumn("InfoHash").AsString().Nullable()
                .WithColumn("DownloadUrl").AsString(int.MaxValue).Nullable()
                .WithColumn("RequiredSeedSeconds").AsInt64().NotNullable().WithDefaultValue(0)
                .WithColumn("RemainingSeedSeconds").AsInt64().NotNullable().WithDefaultValue(0)
                .WithColumn("CurrentSeedSeconds").AsInt64().NotNullable().WithDefaultValue(0)
                .WithColumn("RequiredRatio").AsDouble().Nullable()
                .WithColumn("Ratio").AsDouble().Nullable()
                .WithColumn("SizeBytes").AsInt64().Nullable()
                .WithColumn("ClearanceMode").AsInt32().NotNullable().WithDefaultValue(0)
                .WithColumn("LastActionAt").AsDateTime().Nullable()
                .WithColumn("LastSyncedAt").AsDateTime().NotNullable()
                .WithColumn("State").AsInt32().NotNullable().WithDefaultValue(0)
                .WithColumn("Ignored").AsBoolean().NotNullable().WithDefaultValue(false);

            Create.Index("IX_HnrObligations_Plugin_External")
                .OnTable("HnrObligations")
                .OnColumn("PluginId").Ascending()
                .OnColumn("ExternalId").Ascending();

            Create.Index("IX_HnrObligations_TorrentId")
                .OnTable("HnrObligations")
                .OnColumn("TorrentId");
        }
    }

    public override void Down()
    {
    }
}
