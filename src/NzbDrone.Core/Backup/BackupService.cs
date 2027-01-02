using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NLog;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Messaging.Events;
using Polly;
using Polly.Retry;

namespace NzbDrone.Core.Backup;

public interface IBackupService
{
    BackupInfo CreateBackup(BackupType type = BackupType.Manual);
    List<BackupInfo> GetBackups();
    void DeleteBackup(string fileName);
    Stream GetBackupStream(string fileName);
    void RestoreBackup(string fileName);
}

public class BackupService : IBackupService
{
    private const string BackupFolderName = "Backups";
    private const string ManagedBackupFilePrefix = "seedarr_backup_";
    private const string DbFileName = "seedarr.db";
    private const string ConfigFileName = "config.xml";
    private static readonly byte[] SqliteMagicHeader = { 0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x20, 0x66, 0x6F, 0x72, 0x6D, 0x61, 0x74, 0x20, 0x33, 0x00 };
    private static readonly object BackupLock = new object();

    private static readonly RetryPolicy DefaultVacuumRetryPolicy = Policy
        .Handle<SqliteException>(ex => ex.SqliteErrorCode is 5 or 6)
        .WaitAndRetry(
            new[]
            {
                TimeSpan.FromMilliseconds(500),
                TimeSpan.FromMilliseconds(1000),
                TimeSpan.FromMilliseconds(2000)
            },
            (exception, timeSpan, retryCount, _) =>
            {
                LogManager.GetCurrentClassLogger().Warn(exception, "Database locked during VACUUM INTO, retrying backup attempt {0} after {1}ms", retryCount, timeSpan.TotalMilliseconds);
            });

    private readonly IAppFolderInfo _appFolderInfo;
    private readonly IConnectionStringFactory _connectionStringFactory;
    private readonly IEventAggregator _eventAggregator;
    private readonly IConfigService _configService;
    private readonly Logger _logger;

    public BackupService(IAppFolderInfo appFolderInfo, IConnectionStringFactory connectionStringFactory)
        : this(appFolderInfo, connectionStringFactory, null, null)
    {
    }

    public BackupService(
        IAppFolderInfo appFolderInfo,
        IConnectionStringFactory connectionStringFactory,
        IEventAggregator eventAggregator)
        : this(appFolderInfo, connectionStringFactory, eventAggregator, null)
    {
    }

    public BackupService(
        IAppFolderInfo appFolderInfo,
        IConnectionStringFactory connectionStringFactory,
        IConfigService configService)
        : this(appFolderInfo, connectionStringFactory, null, configService)
    {
    }

    public BackupService(
        IAppFolderInfo appFolderInfo,
        IConnectionStringFactory connectionStringFactory,
        IEventAggregator eventAggregator,
        IConfigService configService)
    {
        _appFolderInfo = appFolderInfo;
        _connectionStringFactory = connectionStringFactory;
        _eventAggregator = eventAggregator;
        _configService = configService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    internal Action<SqliteConnection, string> OnSqliteConnectionConfigured { get; set; }

    internal Func<SqliteCommand, int> ExecuteVacuumCommand { get; set; } = cmd => cmd.ExecuteNonQuery();

    internal RetryPolicy VacuumRetryPolicy { get; set; } = DefaultVacuumRetryPolicy;

    public BackupInfo CreateBackup(BackupType type = BackupType.Manual)
    {
        lock (BackupLock)
        {
            try
            {
                var backupFolder = GetBackupFolder();
                Directory.CreateDirectory(backupFolder);

                var version = BuildInfo.Version.ToString();
                var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss-fff");
                var backupFileName = $"seedarr_backup_{version}_{timestamp}.zip";
                var backupPath = Path.Combine(backupFolder, backupFileName);
                var configPath = Path.Combine(_appFolderInfo.AppDataFolder, ConfigFileName);
                var startedAt = DateTime.UtcNow;

                if (_connectionStringFactory.DatabaseType == DatabaseType.SQLite)
                {
                    var dbPath = Path.Combine(_appFolderInfo.AppDataFolder, DbFileName);

                    if (!File.Exists(dbPath))
                    {
                        var msg = $"Database file not found at {dbPath}, skipping backup";
                        _logger.Warn(msg);
                        _eventAggregator?.PublishEvent(new BackupFailedEvent(type, msg, new FileNotFoundException(msg, dbPath)));
                        return null;
                    }

                    var dbFileInfo = new FileInfo(dbPath);
                    var requiredSpace = (dbFileInfo.Length * 3) + (100 * 1024 * 1024);

                    if (_configService?.SimulationStorageMode != true)
                    {
                        try
                        {
                            var root = Path.GetPathRoot(Path.GetFullPath(_appFolderInfo.AppDataFolder)) ?? "/";
                            var drive = new DriveInfo(root);
                            if (drive.IsReady && drive.AvailableFreeSpace < requiredSpace)
                            {
                                var msg = $"Insufficient disk space to create backup. Required: {requiredSpace / (1024 * 1024)} MB, Available: {drive.AvailableFreeSpace / (1024 * 1024)} MB.";
                                _logger.Warn(msg);
                                var failureEx = new InvalidOperationException(msg);
                                _eventAggregator?.PublishEvent(new BackupFailedEvent(type, msg, failureEx));
                                throw failureEx;
                            }
                        }
                        catch (Exception ex) when (ex is not InvalidOperationException)
                        {
                            _logger.Warn(ex, "Unable to determine free disk space for backup pre-flight check");
                        }
                    }

                    var dbStagingPath = dbPath + $".backup-staging-{Guid.NewGuid():N}";

                    try
                    {
                        if (Directory.Exists(_appFolderInfo.AppDataFolder))
                        {
                            foreach (var staleFile in Directory.GetFiles(_appFolderInfo.AppDataFolder, $"{DbFileName}.backup-staging*"))
                            {
                                try
                                {
                                    File.Delete(staleFile);
                                }
                                catch (Exception ex)
                                {
                                    _logger.Debug(ex, "Failed to clean up stale staging file {0}", staleFile);
                                }
                            }
                        }

                        if (File.Exists(dbStagingPath))
                        {
                            File.Delete(dbStagingPath);
                        }

                        var connStr = DbFactory.CleanSqliteConnectionString(_connectionStringFactory.MainDbConnectionString);
                        using var conn = new SqliteConnection(connStr);
                        conn.DefaultTimeout = 30;
                        conn.Open();

                        using (var pragmaCmd = conn.CreateCommand())
                        {
                            pragmaCmd.CommandText = "PRAGMA busy_timeout = 30000; PRAGMA wal_checkpoint(PASSIVE);";
                            pragmaCmd.ExecuteNonQuery();
                            OnSqliteConnectionConfigured?.Invoke(conn, pragmaCmd.CommandText);
                        }

                        (VacuumRetryPolicy ?? DefaultVacuumRetryPolicy).Execute(() =>
                        {
                            if (conn.State != ConnectionState.Open)
                            {
                                conn.Open();
                            }

                            if (File.Exists(dbStagingPath))
                            {
                                File.Delete(dbStagingPath);
                            }

                            using var cmd = conn.CreateCommand();
#pragma warning disable CA2100 // Internal staging snapshot path
                            cmd.CommandText = $"VACUUM INTO '{dbStagingPath.Replace("'", "''")}';";
#pragma warning restore CA2100
                            (ExecuteVacuumCommand ?? (c => c.ExecuteNonQuery()))(cmd);
                        });

                        using (var zip = ZipFile.Open(backupPath, ZipArchiveMode.Create))
                        {
                            zip.CreateEntryFromFile(dbStagingPath, DbFileName);

                            if (File.Exists(configPath))
                            {
                                zip.CreateEntryFromFile(configPath, ConfigFileName);
                            }

                            CreateManifestEntry(zip, version, "SQLite", false, null);
                        }
                    }
                    finally
                    {
                        if (File.Exists(dbStagingPath))
                        {
                            File.Delete(dbStagingPath);
                        }
                    }
                }
                else
                {
                    var warning = "PostgreSQL backup contains configuration only. External database tools (pg_dump / pg_restore) are required for database backup and restoration.";
                    _logger.Warn("Creating PostgreSQL backup: configuration only (IsConfigOnly = true). External database tools (pg_dump / pg_restore) are required for database restoration.");

                    using (var zip = ZipFile.Open(backupPath, ZipArchiveMode.Create))
                    {
                        if (File.Exists(configPath))
                        {
                            zip.CreateEntryFromFile(configPath, ConfigFileName);
                        }

                        CreateManifestEntry(zip, version, _connectionStringFactory.DatabaseType.ToString(), true, warning);
                    }
                }

                _logger.Info("Backup created: {0}", backupPath);

                var fileInfo = new FileInfo(backupPath);
                var isPostgres = _connectionStringFactory.DatabaseType == DatabaseType.PostgreSQL;

                var backupInfo = new BackupInfo
                {
                    Name = fileInfo.Name,
                    Path = fileInfo.FullName,
                    Size = fileInfo.Length,
                    Time = fileInfo.CreationTimeUtc,
                    IsConfigOnly = isPostgres
                };

                PruneBackups();

                _eventAggregator?.PublishEvent(new BackupCreatedEvent(backupInfo.Path, backupInfo.Name, type, backupInfo.Size));
                _eventAggregator?.PublishEvent(new BackupCompletedEvent(
                    backupInfo.Name,
                    backupInfo.Size,
                    (long)Math.Max(0, (DateTime.UtcNow - startedAt).TotalMilliseconds)));

                return backupInfo;
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                _logger.Error(ex, "Failed to create backup");
                _eventAggregator?.PublishEvent(new BackupFailedEvent(type, ex.Message, ex));
                throw;
            }
        }
    }

    public List<BackupInfo> GetBackups()
    {
        var backupFolder = GetBackupFolder();

        if (!Directory.Exists(backupFolder))
        {
            return new List<BackupInfo>();
        }

        return Directory.GetFiles(backupFolder, "seedarr_backup_*.zip")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new BackupInfo
            {
                Name = f.Name,
                Path = f.FullName,
                Size = f.Length,
                Time = f.CreationTimeUtc,
                IsConfigOnly = DetermineIsConfigOnly(f.FullName)
            })
            .ToList();
    }

    public void DeleteBackup(string fileName)
    {
        if (!IsManagedBackupFileName(Path.GetFileName(fileName)))
        {
            _logger.Warn("Ignoring delete for non-managed backup file name: {0}", fileName);
            return;
        }

        var filePath = GetSafeBackupPath(fileName);

        if (!File.Exists(filePath))
        {
            _logger.Warn("Backup file not found: {0}", filePath);
            return;
        }

        File.Delete(filePath);
        _logger.Info("Backup deleted: {0}", filePath);
    }

    public Stream GetBackupStream(string fileName)
    {
        if (!IsManagedBackupFileName(Path.GetFileName(fileName)))
        {
            return null;
        }

        var filePath = GetSafeBackupPath(fileName);

        if (!File.Exists(filePath))
        {
            return null;
        }

        return new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public void RestoreBackup(string fileName)
    {
        EnsureManagedBackupFileName(fileName);

        var filePath = GetSafeBackupPath(fileName);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Backup file not found", fileName);
        }

        _logger.Warn("Staging restore from {0} - application restart required to complete", filePath);

        var dbPath = Path.Combine(_appFolderInfo.AppDataFolder, DbFileName);
        var dbRestorePath = dbPath + ".restore";
        var configPath = Path.Combine(_appFolderInfo.AppDataFolder, ConfigFileName);
        var configRestorePath = configPath + ".restore";

        using var zip = ZipFile.OpenRead(filePath);

        var isSqlite = _connectionStringFactory == null || _connectionStringFactory.DatabaseType == DatabaseType.SQLite;
        var isPostgres = !isSqlite && _connectionStringFactory?.DatabaseType == DatabaseType.PostgreSQL;

        if (isPostgres)
        {
            _logger.Warn("Restoring PostgreSQL backup: this backup is configuration-only (IsConfigOnly = true). External database tools (pg_restore / pg_dump) are required for database restoration.");
        }

        var dbEntry = zip.GetEntry(DbFileName);

        if (isSqlite && dbEntry == null)
        {
            throw new InvalidOperationException("Database file not found in backup archive");
        }

        if (dbEntry != null)
        {
            if (dbEntry.Length <= 100)
            {
                throw new InvalidDataException($"Database entry in backup archive '{fileName}' is corrupt or too small ({dbEntry.Length} bytes).");
            }

            var tempRestorePath = dbRestorePath + ".tmp";
            try
            {
                dbEntry.ExtractToFile(tempRestorePath, overwrite: true);

                var fileInfo = new FileInfo(tempRestorePath);
                if (fileInfo.Length <= 100)
                {
                    throw new InvalidDataException($"Extracted database file from backup archive '{fileName}' is corrupt or too small ({fileInfo.Length} bytes).");
                }

                using (var fs = new FileStream(tempRestorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var headerBytes = new byte[16];
                    var read = fs.Read(headerBytes, 0, headerBytes.Length);

                    if (read < 16 || !headerBytes.SequenceEqual(SqliteMagicHeader))
                    {
                        throw new InvalidDataException($"Database entry in backup archive '{fileName}' does not contain a valid SQLite database header.");
                    }
                }

                VerifySqliteIntegrity(tempRestorePath, fileName);

                File.Move(tempRestorePath, dbRestorePath, overwrite: true);
                _logger.Info("Database restore staged at {0}; swap will occur on next startup", dbRestorePath);
            }
            finally
            {
                if (File.Exists(tempRestorePath))
                {
                    try
                    {
                        File.Delete(tempRestorePath);
                    }
                    catch (Exception ex)
                    {
                        _logger.Debug(ex, "Failed to delete temporary restore file {0}", tempRestorePath);
                    }
                }
            }
        }

        var configEntry = zip.GetEntry(ConfigFileName);
        if (configEntry != null)
        {
            configEntry.ExtractToFile(configRestorePath, overwrite: true);
            _logger.Info("Config restore staged at {0}; swap will occur on next startup", configRestorePath);
        }
    }

    private string GetBackupFolder()
    {
        return Path.Combine(_appFolderInfo.AppDataFolder, BackupFolderName);
    }

    private string GetSafeBackupPath(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        return Path.Combine(GetBackupFolder(), safeName);
    }

    private static bool IsManagedBackupFileName(string fileName)
    {
        return !string.IsNullOrWhiteSpace(fileName)
            && fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && fileName.StartsWith(ManagedBackupFilePrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureManagedBackupFileName(string fileName)
    {
        if (!IsManagedBackupFileName(Path.GetFileName(fileName)))
        {
            throw new FileNotFoundException("Backup file not found", fileName);
        }
    }

    private void PruneBackups()
    {
        try
        {
            var maxBackups = _configService?.MaxBackups ?? 10;
            var retentionDays = _configService?.BackupRetentionDays ?? 28;

            var allBackups = GetBackups();
            var toDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (maxBackups > 0 && allBackups.Count > maxBackups)
            {
                foreach (var backup in allBackups.Skip(maxBackups))
                {
                    toDelete.Add(backup.Name);
                }
            }

            if (retentionDays > 0)
            {
                var cutoffTime = DateTime.UtcNow.AddDays(-retentionDays);
                foreach (var backup in allBackups)
                {
                    if (backup.Time < cutoffTime)
                    {
                        toDelete.Add(backup.Name);
                    }
                }
            }

            foreach (var fileName in toDelete)
            {
                _logger.Info("Pruning old backup: {0}", fileName);
                DeleteBackup(fileName);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Failed to prune old backups");
        }
    }

    private static void VerifySqliteIntegrity(string dbPath, string fileName)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            using var conn = new SqliteConnection(connStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check;";
            using var reader = cmd.ExecuteReader();

            var checkResults = new List<string>();
            while (reader.Read())
            {
                checkResults.Add(reader.GetString(0));
            }

            if (checkResults.Count == 0 || !checkResults.All(r => string.Equals(r, "ok", StringComparison.OrdinalIgnoreCase)))
            {
                var error = checkResults.Count == 0 ? "No result returned" : string.Join("; ", checkResults);
                throw new InvalidDataException($"SQLite integrity check failed for backup archive '{fileName}': {error}");
            }
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException($"SQLite integrity check failed for backup archive '{fileName}': {ex.Message}", ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static bool DetermineIsConfigOnly(string zipFilePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipFilePath);
            var manifestEntry = zip.GetEntry("manifest.json");
            if (manifestEntry != null)
            {
                using var stream = manifestEntry.Open();
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                var manifest = JsonSerializer.Deserialize<BackupManifest>(json);
                if (manifest != null)
                {
                    return manifest.IsConfigOnly;
                }
            }

            return zip.GetEntry(DbFileName) == null;
        }
        catch
        {
            return false;
        }
    }

    private static void CreateManifestEntry(ZipArchive zip, string version, string dbType, bool isConfigOnly, string warning)
    {
        var manifestEntry = zip.CreateEntry("manifest.json");
        using var stream = manifestEntry.Open();
        using var writer = new StreamWriter(stream);
        var manifest = new BackupManifest
        {
            Version = version,
            CreatedAt = DateTime.UtcNow,
            DatabaseType = dbType,
            IsConfigOnly = isConfigOnly,
            Warning = warning
        };
        var json = JsonSerializer.Serialize(manifest);
        writer.Write(json);
    }
}
