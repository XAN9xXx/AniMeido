using AniMeido.Contracts;
using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services
{
    /// <summary>
    /// 使用 SQLite 在线备份 API（BackupDatabase）确保运行时备份的一致性。
    /// 备份目录由 IAppDataPaths.BackupDirectory 提供。
    /// 日常和手动备份共用十个名额，升级前的两个快照单独保留。
    /// </summary>
    public class BackupService
    {
        private readonly SqliteConnectionFactory _dbFactory;
        private readonly string _backupDir;
        private const int MaxBackups = 10;
        private const int MaxUpdateBackups = 2;
        public string UpdateBackupDirectory => Path.Combine(_backupDir, "update");

        public BackupService(SqliteConnectionFactory dbFactory, IAppDataPaths paths)
        {
            _dbFactory = dbFactory;
            _backupDir = paths.BackupDirectory;
            Directory.CreateDirectory(_backupDir);
        }

        public Task<string> BackupAsync() => BackupAsync(previousVersion: null, onDeleteFailure: null);

        /// <summary>升级前传入原结构版本。未指定清理失败处理时，删除异常由调用者处理。</summary>
        public async Task<string> BackupAsync(int? previousVersion, Action<string, Exception>? onDeleteFailure)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            var directory = previousVersion.HasValue ? UpdateBackupDirectory : _backupDir;
            Directory.CreateDirectory(directory);

            var suffix = Guid.NewGuid().ToString("N")[..8];
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var fileName = previousVersion.HasValue
                ? $"AniMeido-before-v{previousVersion}-to-v{PersonalDatabaseSchema.CurrentVersion}-{timestamp}-{suffix}.db"
                : $"AniMeido-{timestamp}-{suffix}.db";
            var backupPath = Path.Combine(directory, fileName);
            using (var source = await _dbFactory.OpenAsync())
            {
                using (var checkpoint = source.CreateCommand())
                {
                    checkpoint.CommandText = "PRAGMA wal_checkpoint(FULL)";
                    await checkpoint.ExecuteNonQueryAsync();
                }
                await WriteSnapshotAsync(source, backupPath);
            }

            // 同一秒内文件名末尾的随机数不代表先后；本次已发布的快照必须保留。
            var limit = previousVersion.HasValue ? MaxUpdateBackups : MaxBackups;
            var obsolete = EnumerateBackups(previousVersion.HasValue)
                .Where(path => !string.Equals(path, backupPath, StringComparison.Ordinal))
                .Skip(limit - 1);
            foreach (var old in obsolete)
            {
                try { File.Delete(old); }
                catch (Exception ex) when (onDeleteFailure is not null && ex is IOException or UnauthorizedAccessException)
                {
                    onDeleteFailure(old, ex);
                }
            }
            return backupPath;
        }

        /// <summary>按恢复优先级从新到旧列举指定类别，轮换和恢复使用相同的候选范围。</summary>
        public IEnumerable<string> EnumerateBackups(bool beforeMigration)
        {
            if (!beforeMigration)
                return Directory.GetFiles(_backupDir, "AniMeido-*.db", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(path => path);

            // 文件名前面的结构版本不表示新旧；最后三段是日期、时间与随机后缀。
            return Directory.GetFiles(UpdateBackupDirectory, "AniMeido-before-*.db", SearchOption.TopDirectoryOnly)
                .OrderByDescending(path => string.Join("-",
                    Path.GetFileNameWithoutExtension(path).Split('-').TakeLast(3)), StringComparer.Ordinal);
        }

        private static async Task WriteSnapshotAsync(SqliteConnection source, string backupPath)
        {
            // 正式名称只指向已关闭的完整快照。即使备份时进程退出，临时文件也不会参与恢复和轮换。
            var temporary = backupPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using (var destination = new SqliteConnection(
                    new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
                {
                    await destination.OpenAsync();
                    source.BackupDatabase(destination);
                    if (!await HasSnapshotTablesAsync(destination))
                        throw new InvalidDataException("数据库尚未初始化，未生成备份。");
                }
                File.Move(temporary, backupPath);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }

        // SQLite 认为零字节文件和没有业务表的空库也能通过 integrity_check。
        public static async Task<bool> HasSnapshotTablesAsync(
            SqliteConnection connection, CancellationToken cancellationToken = default)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*')";
            return (long)(await command.ExecuteScalarAsync(cancellationToken))! != 0;
        }

        public async Task RestoreAsync(
            string backupPath,
            CancellationToken cancellationToken = default)
        {
            using var operation = _dbFactory.Access.BeginExclusive();
            await operation.WaitForDrainAsync(cancellationToken);
            ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
            if (!File.Exists(backupPath))
            {
                throw new FileNotFoundException(
                    "数据库备份不存在。",
                    backupPath);
            }

            await using var backup = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            await backup.OpenAsync(cancellationToken);
            if (!await HasSnapshotTablesAsync(backup, cancellationToken))
                throw new InvalidDataException("备份为空，未替换当前数据库。");
            await using var destination = await _dbFactory.OpenAsync(
                cancellationToken);
            backup.BackupDatabase(destination);
        }
    }
}
