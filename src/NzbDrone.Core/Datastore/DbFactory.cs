using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using FluentMigrator.Runner;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NLog;
using Npgsql;

namespace NzbDrone.Core.Datastore;

public interface IDbFactory
{
    IDatabase Create(DatabaseType dbType, string connectionString);
}

public class SqliteDoubleTypeHandler : SqlMapper.TypeHandler<double>
{
    public override void SetValue(IDbDataParameter parameter, double value)
    {
        parameter.Value = value;
    }

    public override double Parse(object value)
    {
        if (value == null || value is DBNull)
        {
            return 0;
        }

        return Convert.ToDouble(value);
    }
}

public class TimeOnlyTypeHandler : SqlMapper.TypeHandler<TimeOnly>
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public override void SetValue(IDbDataParameter parameter, TimeOnly value)
    {
        parameter.Value = value.ToString("HH:mm:ss");
    }

    public override TimeOnly Parse(object value)
    {
        if (value is TimeOnly timeOnly)
        {
            return timeOnly;
        }

        if (value == null || value is DBNull)
        {
            return default;
        }

        if (value is not string text || string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        try
        {
            return TimeOnly.Parse(text);
        }
        catch (FormatException ex)
        {
            Logger.Warn(ex, "Failed to parse TimeOnly from database value: {0}", text);
            return default;
        }
    }
}

public class DbFactory : IDbFactory
{
    private static readonly object TypeHandlersLock = new();
    private static bool _typeHandlersRegistered;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public IDatabase Create(DatabaseType dbType, string connectionString)
    {
        TableRegistration.RegisterTables();

        RegisterTypeHandlers();

        _logger.Info("Creating {0} database: {1}", dbType, RedactConnectionString(dbType, connectionString));

        var migrationConnectionString = GetMigrationConnectionString(dbType, connectionString);
        var sqliteConnectionString = dbType == DatabaseType.SQLite ? migrationConnectionString : connectionString;

        if (dbType == DatabaseType.SQLite)
        {
            EnableSqlitePragmas(sqliteConnectionString);
        }

        RunMigrations(dbType, migrationConnectionString);

        if (dbType == DatabaseType.SQLite)
        {
            EnableSqlitePragmas(sqliteConnectionString);
        }

        Func<IDbConnection> factory = dbType switch
        {
            DatabaseType.PostgreSQL => () => new NpgsqlConnection(connectionString),
            _ => () =>
            {
                var conn = new SqliteConnection(sqliteConnectionString);
                conn.StateChange += (sender, args) =>
                {
                    if (args.CurrentState == ConnectionState.Open && sender is SqliteConnection sqliteConn)
                    {
                        using var cmd = sqliteConn.CreateCommand();
                        cmd.CommandText = "PRAGMA busy_timeout=30000;";
                        cmd.ExecuteNonQuery();
                    }
                };
                return conn;
            }
        };

        return new Database(factory, dbType);
    }

    private static void RegisterTypeHandlers()
    {
        lock (TypeHandlersLock)
        {
            if (!_typeHandlersRegistered)
            {
                SqlMapper.AddTypeHandler(new SqliteDoubleTypeHandler());
                SqlMapper.AddTypeHandler(new TimeOnlyTypeHandler());
                SqlMapper.AddTypeHandler(new EmbeddedDocumentConverter<List<int>>());
                SqlMapper.AddTypeHandler(new EmbeddedDocumentConverter<List<string>>());
                _typeHandlersRegistered = true;
            }
        }
    }

    public static string GetMigrationConnectionString(DatabaseType dbType, string connectionString)
    {
        return dbType == DatabaseType.SQLite ? CleanSqliteConnectionString(connectionString) : connectionString;
    }

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static string CleanSqliteConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var busyTimeoutMatch = Regex.Match(
            connectionString,
            @"(?i)Busy\s+Timeout\s*=\s*(\d+)",
            RegexOptions.None,
            RegexTimeout);

        var defaultTimeoutMatch = Regex.Match(
            connectionString,
            @"(?i)Default\s+Timeout\s*=\s*(\d+)",
            RegexOptions.None,
            RegexTimeout);

        // Remove unsupported "Busy Timeout" parameter to prevent Microsoft.Data.Sqlite keyword exceptions
        var cleaned = Regex.Replace(
            connectionString,
            @"(?i)Busy\s+Timeout\s*=\s*[^;]+;?",
            "",
            RegexOptions.None,
            RegexTimeout);

        // Remove Cache=Shared to restore WAL fine-grained page-level multi-reader concurrency
        cleaned = Regex.Replace(
            cleaned,
            @"(?i)Cache\s*=\s*Shared\s*;?",
            "",
            RegexOptions.None,
            RegexTimeout).Trim();

        var timeoutSeconds = 30;
        if (defaultTimeoutMatch.Success && int.TryParse(defaultTimeoutMatch.Groups[1].Value, out var parsedDefaultTimeout))
        {
            timeoutSeconds = parsedDefaultTimeout;
        }
        else if (busyTimeoutMatch.Success && int.TryParse(busyTimeoutMatch.Groups[1].Value, out var parsedBusyTimeout))
        {
            timeoutSeconds = parsedBusyTimeout >= 1000 ? parsedBusyTimeout / 1000 : parsedBusyTimeout;
        }

        if (!Regex.IsMatch(cleaned, @"(?i)Default\s+Timeout\s*=", RegexOptions.None, RegexTimeout))
        {
            var separator = cleaned.EndsWith(';') || string.IsNullOrEmpty(cleaned) ? "" : ";";
            cleaned = $"{cleaned}{separator}Default Timeout={timeoutSeconds};";
        }

        if (!Regex.IsMatch(cleaned, @"(?i)Foreign\s+Keys\s*=", RegexOptions.None, RegexTimeout))
        {
            var separator = cleaned.EndsWith(';') || string.IsNullOrEmpty(cleaned) ? "" : ";";
            cleaned = $"{cleaned}{separator}Foreign Keys=True;";
        }

        return cleaned;
    }

    public static string GetSqliteDbPath(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var cleaned = CleanSqliteConnectionString(connectionString);
        var builder = new SqliteConnectionStringBuilder(cleaned);
        var dataSource = builder.DataSource;

        if (string.IsNullOrWhiteSpace(dataSource)
            || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetFullPath(dataSource);
    }

    public string CreatePreMigrationSnapshot(string connectionString)
    {
        var dbPath = GetSqliteDbPath(connectionString);
        if (dbPath == null || !File.Exists(dbPath))
        {
            return null;
        }

        string snapshotPath = null;
        try
        {
            var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            snapshotPath = $"{dbPath}.pre-migration-{timestamp}.bak";
            if (File.Exists(snapshotPath))
            {
                var counter = 1;
                while (File.Exists($"{dbPath}.pre-migration-{timestamp}_{counter}.bak"))
                {
                    counter++;
                }

                snapshotPath = $"{dbPath}.pre-migration-{timestamp}_{counter}.bak";
            }

            if (Directory.Exists(snapshotPath))
            {
                throw new IOException($"Snapshot destination is a directory: {snapshotPath}");
            }

            // Pages are copied through the connection. Opening the live file with
            // File.Copy and then closing that descriptor drops every POSIX advisory
            // lock this process holds on the inode (SQLite howtocorrupt §2.2). The
            // next external connection then unlinks the WAL and SHM, and pooled
            // handles are left on deleted inodes until restart (SQLITE_IOERR).
            BackupSqliteDatabase(connectionString, snapshotPath);
            _logger.Info("Created pre-migration database snapshot at {0}", snapshotPath);

            PrunePreMigrationSnapshots(dbPath, 3, _logger);

            return snapshotPath;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Failed to create pre-migration database snapshot for {0}", dbPath);
            if (!string.IsNullOrEmpty(snapshotPath))
            {
                DeleteSnapshotArtifacts(snapshotPath);
            }

            return null;
        }
    }

    public static void PrunePreMigrationSnapshots(string dbPath, int maxToRetain = 3, Logger logger = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(dbPath);
            if (string.IsNullOrEmpty(dir))
            {
                dir = Directory.GetCurrentDirectory();
            }

            if (!Directory.Exists(dir))
            {
                return;
            }

            var fileName = Path.GetFileName(dbPath);
            var searchPattern = $"{fileName}.pre-migration-*.bak";
            var snapshots = Directory.GetFiles(dir, searchPattern)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (snapshots.Count > maxToRetain)
            {
                foreach (var oldSnapshot in snapshots.Skip(maxToRetain))
                {
                    try
                    {
                        File.Delete(oldSnapshot);
                        logger?.Info("Pruned old pre-migration database snapshot: {0}", oldSnapshot);
                    }
                    catch (Exception ex)
                    {
                        logger?.Warn(ex, "Failed to prune old pre-migration snapshot: {0}", oldSnapshot);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger?.Warn(ex, "Failed to prune pre-migration database snapshots for {0}", dbPath);
        }
    }

    private static void BackupSqliteDatabase(string connectionString, string snapshotPath)
    {
        using var source = new SqliteConnection(connectionString);
        source.Open();
        using (var pragma = source.CreateCommand())
        {
            pragma.CommandText = "PRAGMA busy_timeout = 30000;";
            pragma.ExecuteNonQuery();
        }

        var destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = snapshotPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using var destination = new SqliteConnection(destinationConnectionString);
        destination.Open();
        source.BackupDatabase(destination);

        // The backup copies the source header, which may mark the snapshot as WAL.
        // Checkpoint before close so the .bak file is self-contained and a restore
        // does not depend on a sidecar that this process is about to drop.
        using var checkpoint = destination.CreateCommand();
        checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        checkpoint.ExecuteNonQuery();
    }

    private void DeleteSnapshotArtifacts(string snapshotPath)
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            var path = snapshotPath + suffix;
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Failed to delete partial pre-migration snapshot file {0}", path);
            }
        }
    }

    private void EnableSqlitePragmas(string connectionString)
    {
        try
        {
            using var conn = new SqliteConnection(connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA auto_vacuum = INCREMENTAL;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 30000;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "PRAGMA auto_vacuum;";
            var currentMode = Convert.ToInt32(cmd.ExecuteScalar());
            if (currentMode != 2)
            {
                cmd.CommandText = "PRAGMA auto_vacuum = INCREMENTAL; VACUUM;";
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Failed to apply SQLite pragmas");
        }
    }

    private static string RedactConnectionString(DatabaseType dbType, string connectionString)
    {
        if (dbType == DatabaseType.PostgreSQL)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            return $"Host={builder.Host};Database={builder.Database}";
        }

        var sqliteBuilder = new SqliteConnectionStringBuilder(CleanSqliteConnectionString(connectionString));
        return $"Data Source={sqliteBuilder.DataSource}";
    }

    private void RunMigrations(DatabaseType dbType, string connectionString)
    {
        string snapshotPath = null;
        if (dbType == DatabaseType.SQLite)
        {
            snapshotPath = CreatePreMigrationSnapshot(connectionString);
        }

        var services = new ServiceCollection();

        services.AddFluentMigratorCore()
            .ConfigureRunner(rb =>
            {
                if (dbType == DatabaseType.PostgreSQL)
                {
                    rb.AddPostgres();
                }
                else
                {
                    rb.AddSQLite();
                }

                rb.WithGlobalConnectionString(connectionString)
                    .ScanIn(Assembly.GetExecutingAssembly()).For.Migrations();
            })
            .AddLogging(lb => lb.AddFluentMigratorConsole());

        using var serviceProvider = services.BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();

        if (dbType == DatabaseType.SQLite)
        {
            try
            {
                runner.Processor.Execute("PRAGMA auto_vacuum = INCREMENTAL; PRAGMA busy_timeout = 30000; PRAGMA foreign_keys = ON;");
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to apply SQLite pragmas to migration runner connection");
            }
        }

        try
        {
            runner.MigrateUp();
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrEmpty(snapshotPath))
            {
                _logger.Error(ex, "Database migration failed. A pre-migration snapshot is available at: {0}. Restore this backup file to recover the database.", snapshotPath);
            }
            else
            {
                _logger.Error(ex, "Database migration failed");
            }

            throw;
        }

        _logger.Info("Database migrations complete");
    }
}
