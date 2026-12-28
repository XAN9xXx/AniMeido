using AniMeido.Contracts;
using AniMeido.Plugin.Base.Services;
using AniMeido.Updates.Install;
using Microsoft.Data.Sqlite;

namespace AniMeido.App.Services
{
    /// <summary>
    /// 数据库服务：初始化、自动备份、版本迁移、损坏检测。
    /// </summary>
    public class DatabaseService
    {
        private readonly SqliteConnectionFactory _dbFactory;
        private readonly BackupService _backups;
        private readonly InstalledAppContext? _installedApp;

        public string DbPath { get; }

        public string LogDir { get; }

        public string BackupDir { get; }

        private const string PublicIdMigrationBackupKey = "public-id-migration-backup";

        private const int RestoreStepMaxAttempts = 20;
        private const int RestoreStepRetryDelayMilliseconds = 100;
        private const int RestoreStepRetryBudgetMilliseconds = 2000;
        private const int RestoreSqliteTimeoutSeconds = 1;

        public DatabaseService(SqliteConnectionFactory dbFactory, IAppDataPaths paths)
            : this(dbFactory, paths, null)
        {
        }

        public DatabaseService(SqliteConnectionFactory dbFactory, IAppDataPaths paths,
            InstalledAppContext? installedApp = null)
        {
            _dbFactory = dbFactory;
            _installedApp = installedApp;
            DbPath = dbFactory.DatabasePath;
            LogDir = paths.LogDirectory;
            BackupDir = paths.BackupDirectory;
            Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
            Directory.CreateDirectory(LogDir);
            _backups = new BackupService(dbFactory, paths);
        }

        public async Task InitializeAsync()
        {
            DatabaseRollback.EnsureDatabaseReady(DbPath);
            try
            {
                using var connection = await _dbFactory.OpenAsync();
                using (var pragmaCmd = connection.CreateCommand())
                {
                    pragmaCmd.CommandText = "PRAGMA journal_mode=WAL";
                    await pragmaCmd.ExecuteNonQueryAsync();
                }
                var previousVersion = await DatabaseSchema.GetSchemaVersionAsync(connection);
                var backupPath = await PrepareMigrationAsync(connection, previousVersion);

                await DatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
                await CreateConfigTableAsync(connection);
                await DatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
                if (backupPath is not null)
                    await SetConfigAsync(connection, PublicIdMigrationBackupKey, backupPath);
                await DatabaseSchema.RunMigrationsAsync(connection);
                try
                {
                    await DatabaseSchema.UpgradeEmptyDatabaseAsync(connection);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is not (11 or 26))
                {
                    // 空库也可能在 v9 事务中失败；留在 v8，由主窗口的迁移阻塞页重试。
                    Serilog.Log.Warning(ex, "Empty database public ID migration deferred to startup retry");
                }
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
            {
                try
                {
                    var restored = await TryRestoreFromBackupAsync();
                    if (!restored)
                        throw new InvalidOperationException("数据库文件已损坏，且没有可用备份。请手动删除数据库文件后重启应用。", ex);
                    return;
                }
                catch (DatabaseRestoreUnavailableException restoreException)
                {
                    throw new InvalidOperationException(
                        "数据库文件已损坏；备份文件暂时被其他程序占用，未执行恢复。请稍后重启 AniMeido 再试。",
                        restoreException);
                }
            }
            catch (IOException) when (!File.Exists(DbPath))
            {
            }
            await BackupAsync();
        }

        public async Task BackupAsync(bool throwOnFailure = false)
        {
            try
            {
                await _backups.BackupAsync(previousVersion: null, onDeleteFailure: LogBackupDeletionFailure);
            }
#pragma warning disable CA1031 // 常规启动备份失败时仍可使用当前数据库；升级前备份不走此降级路径。
            catch (Exception ex) when (!throwOnFailure)
            {
                Serilog.Log.Warning(ex, "Database backup failed; initialization can continue.");
            }
#pragma warning restore CA1031
        }

        private static void LogBackupDeletionFailure(string path, Exception error)
            => Serilog.Log.Warning(error, "Failed to delete old database backup {Backup}.", path);

        public async Task<bool> TryRestoreFromBackupAsync()
        {
            SqliteConnection.ClearAllPools();
            await foreach (var backup in EnumerateRestoreBackupsAsync())
            {
                var temporaryPath = Path.Combine(
                    Path.GetDirectoryName(DbPath)!, $".AniMeido-restore-{Guid.NewGuid():N}.db");
                var restored = false;
                DatabaseRestoreUnavailableException? restoreFailure = null;
                try
                {
                    var validBackup = false;
                    try
                    {
                        await RetryRestoreStepAsync(async () =>
                        {
                            using var test = new SqliteConnection(new SqliteConnectionStringBuilder
                            {
                                DataSource = backup,
                                Mode = SqliteOpenMode.ReadOnly,
                                Pooling = false,
                                DefaultTimeout = RestoreSqliteTimeoutSeconds,
                            }.ToString());
                            await test.OpenAsync();
                            validBackup = await BackupService.HasSnapshotTablesAsync(test) && await CheckIntegrityAsync(test);
                        }, "Open and check backup", backup);
                    }
                    catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
                    {
                        Serilog.Log.Warning(ex, "Database backup {Backup} is corrupt or not a database.", backup);
                        continue;
                    }
                    if (!validBackup)
                        continue;

                    await RetryRestoreStepAsync(() =>
                    {
                        // 一次复制失败可能留下部分临时文件；下一次只覆盖本次创建的临时路径。
                        File.Copy(backup, temporaryPath, overwrite: true);
                        return Task.CompletedTask;
                    }, "Copy backup", $"{backup} -> {temporaryPath}");
                    var validTemporaryDatabase = false;
                    try
                    {
                        await RetryRestoreStepAsync(async () =>
                        {
                            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                            {
                                DataSource = temporaryPath,
                                Mode = SqliteOpenMode.ReadWrite,
                                Pooling = false,
                                DefaultTimeout = RestoreSqliteTimeoutSeconds,
                            }.ToString());
                            await connection.OpenAsync();
                            if (!await BackupService.HasSnapshotTablesAsync(connection))
                                return;
                            await DatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
                            await CreateConfigTableAsync(connection);
                            await DatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
                            await DatabaseSchema.RunMigrationsAsync(connection);
                            validTemporaryDatabase = await CheckIntegrityAsync(connection);
                            if (!validTemporaryDatabase)
                                return;

                            // 迁移的 WAL 写入必须在移动临时主文件之前落盘。
                            using var checkpoint = connection.CreateCommand();
                            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                            if (Convert.ToInt32(await checkpoint.ExecuteScalarAsync()) != 0)
                                throw new SqliteException("Restore database checkpoint is busy.", 5);
                        }, "Prepare and check temporary database", temporaryPath);
                    }
#pragma warning disable CA1031 // 非暂时性的补表/迁移失败说明该备份不可用；暂时性访问失败必须中止，不能退回旧备份
                    catch (Exception ex) when (ex is not DatabaseRestoreUnavailableException && !IsRestoreUnavailable(ex))
                    {
                        Serilog.Log.Warning(ex, "Database backup {Backup} could not be migrated.", backup);
                        continue;
                    }
#pragma warning restore CA1031
                    if (!validTemporaryDatabase)
                        continue;

                    // 最终移动是提交点：先清理临时 sidecar，不能安装成功后才因清理失败报告未恢复。
                    await DeleteRestoreTemporaryFilesAsync(temporaryPath, includeMainFile: false);
                    await ReplaceDatabaseAsync(temporaryPath);
                    restored = true;
                    return true;
                }
                catch (DatabaseRestoreUnavailableException ex)
                {
                    restoreFailure = ex;
                    throw;
                }
                finally
                {
                    if (!restored)
                    {
                        try
                        {
                            await DeleteRestoreTemporaryFilesAsync(temporaryPath);
                        }
                        catch (DatabaseRestoreUnavailableException) when (restoreFailure is not null)
                        {
                            // 清理步骤已记录 Warning；保留中止恢复的原始异常，不让清理异常覆盖它。
                        }
                    }
                }
            }
            return false;
        }

        private async Task<string?> PrepareMigrationAsync(SqliteConnection connection, int previousVersion)
        {
            if (previousVersion is <= 0 or >= DatabaseSchema.CurrentVersion)
                return null;

            var backupPath = await FindMigrationBackupAsync(connection, previousVersion)
                ?? await _backups.BackupAsync(previousVersion, LogBackupDeletionFailure);

            // 复用旧备份也要重新登记；配置标记不能证明启动器已保存恢复路径。
            _installedApp?.RecordMigration(backupPath);
            return backupPath;
        }

        private static async Task<string?> FindMigrationBackupAsync(SqliteConnection connection, int previousVersion)
        {
            // 停在 v8 等待联网迁移时保留最初的升级前快照，避免重启滚掉它。
            if (previousVersion != DatabaseSchema.OfflineVersion)
                return null;

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Value FROM config WHERE Key=@key";
            command.Parameters.AddWithValue("@key", PublicIdMigrationBackupKey);
            if (await command.ExecuteScalarAsync() is not string path || !File.Exists(path))
                return null;

            using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            try
            {
                await backup.OpenAsync();
                if (!await BackupService.HasSnapshotTablesAsync(backup)
                    || !await CheckIntegrityAsync(backup)
                    || await DatabaseSchema.GetSchemaVersionAsync(backup) > previousVersion)
                    throw new InvalidDataException("升级前备份不可用，数据库尚未升级。请先检查备份。");
                return path;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
            {
                // 损坏的是备份，不能让启动入口误判当前数据库已损坏并自动替换它。
                throw new InvalidDataException("升级前备份已损坏，数据库尚未升级。请先检查备份。", ex);
            }
        }

        private static async Task SetConfigAsync(SqliteConnection connection, string key, string value)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO config(Key,Value) VALUES(@key,@value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value";
            command.Parameters.AddWithValue("@key", key);
            command.Parameters.AddWithValue("@value", value);
            await command.ExecuteNonQueryAsync();
        }

        private async IAsyncEnumerable<string> EnumerateRestoreBackupsAsync()
        {
            string[] backups = [];
            await RetryRestoreStepAsync(() =>
            {
                backups = _backups.EnumerateBackups(beforeMigration: false).ToArray();
                return Task.CompletedTask;
            }, "Enumerate backups", BackupDir);
            foreach (var backup in backups)
                yield return backup;

            // 只有顶层候选全部不可用才枚举更新备份；目录不存在属于正常的旧安装状态。
            await RetryRestoreStepAsync(() =>
            {
                try { backups = _backups.EnumerateBackups(beforeMigration: true).ToArray(); }
                catch (DirectoryNotFoundException) { backups = []; }
                return Task.CompletedTask;
            }, "Enumerate update backups", _backups.UpdateBackupDirectory);
            foreach (var backup in backups)
                yield return backup;
        }

        private static async Task<bool> CheckIntegrityAsync(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            var result = await command.ExecuteScalarAsync();
            if (result?.ToString() == "ok")
                return true;

            Serilog.Log.Warning("Database integrity check failed for {Database}: {Result}", connection.DataSource, result);
            return false;
        }

        private async Task ReplaceDatabaseAsync(string temporaryPath)
        {
            var corruptDirectory = Path.Combine(BackupDir, "corrupt");
            await RetryRestoreStepAsync(() =>
            {
                Directory.CreateDirectory(corruptDirectory);
                return Task.CompletedTask;
            }, "Create corrupt archive directory", corruptDirectory);
            var corruptPath = Path.Combine(corruptDirectory,
                $"AniMeido-corrupt-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.db");
            var moved = new List<(string Original, string Archived)>();
            var marker = DatabaseRollback.BeginReplacement(DbPath, corruptPath);
            try
            {
                foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                {
                    var original = DbPath + suffix;
                    if (!File.Exists(original))
                        continue;

                    var archived = corruptPath + suffix;
                    await RetryRestoreStepAsync(() =>
                    {
                        File.Move(original, archived);
                        return Task.CompletedTask;
                    }, "Archive original database file", $"{original} -> {archived}");
                    moved.Add((original, archived));
                }

                await RetryRestoreStepAsync(() =>
                {
                    File.Move(temporaryPath, DbPath);
                    return Task.CompletedTask;
                }, "Install restored database", $"{temporaryPath} -> {DbPath}");
            }
#pragma warning disable CA1031 // 替换失败时逐项重试回滚；某项回滚仍失败不能阻止其他项恢复原位
            catch
            {
                var recovered = true;
                foreach (var (original, archived) in moved.AsEnumerable().Reverse())
                {
                    try
                    {
                        await RetryRestoreStepAsync(() =>
                        {
                            File.Move(archived, original);
                            return Task.CompletedTask;
                        }, "Roll back archived database file", $"{archived} -> {original}");
                    }
                    catch (DatabaseRestoreUnavailableException)
                    {
                        // 重试用尽已经记录 Warning；继续回滚其余文件，保留恢复标记。
                        recovered = false;
                    }
                    catch (Exception ex)
                    {
                        recovered = false;
                        Serilog.Log.Warning(ex, "Failed to return {Archived} to {Original} after restore failure.", archived, original);
                    }
                }

                if (recovered)
                    File.Delete(marker);
                throw;
            }
#pragma warning restore CA1031
            File.Delete(marker);
        }

        private static async Task DeleteRestoreTemporaryFilesAsync(string dbPath, bool includeMainFile = true)
        {
            DatabaseRestoreUnavailableException? cleanupFailure = null;
            var suffixes = includeMainFile ? new[] { "", "-wal", "-shm", "-journal" } : new[] { "-wal", "-shm", "-journal" };
            foreach (var suffix in suffixes)
            {
                var path = dbPath + suffix;
                try
                {
                    await RetryRestoreStepAsync(() =>
                    {
                        File.Delete(path);
                        return Task.CompletedTask;
                    }, "Delete restore temporary file", path);
                }
                catch (DatabaseRestoreUnavailableException ex)
                {
                    cleanupFailure ??= ex;
                }
            }
            if (cleanupFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }

        private static bool IsRestoreUnavailable(Exception exception)
            => exception is IOException or UnauthorizedAccessException
                || exception is SqliteException { SqliteErrorCode: 5 or 6 or 10 or 14 };

        private static async Task RetryRestoreStepAsync(Func<Task> operation, string step, string path)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await operation();
                    return;
                }
                catch (Exception ex) when (IsRestoreUnavailable(ex))
                {
                    var remaining = RestoreStepRetryBudgetMilliseconds - elapsed.ElapsedMilliseconds;
                    if (attempt == RestoreStepMaxAttempts || remaining <= 0)
                    {
                        Serilog.Log.Warning(ex, "Database restore step {Step} for {Path} failed after {Attempts} attempts in {ElapsedMilliseconds} ms.",
                            step, path, attempt, elapsed.ElapsedMilliseconds);
                        throw new DatabaseRestoreUnavailableException(
                            $"Database restore step '{step}' for '{path}' is temporarily unavailable.", ex);
                    }

                    await Task.Delay((int)Math.Min(RestoreStepRetryDelayMilliseconds, remaining));
                }
            }
        }

        private static async Task CreateConfigTableAsync(
            SqliteConnection connection)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
