using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ICSharpCode.SharpZipLib.Zip;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;
using SimpleAutoBackup.Models;

namespace SimpleAutoBackup.Services;

public sealed record BackupProgress(long BytesProcessed, long TotalBytes, string CurrentFile);

public sealed class BackupDataService
{
    private readonly string _jobListDirectory;
    private readonly string _logsDirectory;

    public BackupDataService(string dataRoot)
    {
        _jobListDirectory = Path.Combine(dataRoot, "data", "job_list");
        _logsDirectory = Path.Combine(dataRoot, "data", "logs");
    }

    public List<BackupJob> LoadJobs()
    {
        Directory.CreateDirectory(_jobListDirectory);
        return Directory
            .EnumerateFiles(_jobListDirectory, "*.json")
            .Select(ReadJob)
            .OrderBy(job => job.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public BackupJob LoadJob(string jobId) => ReadJob(GetJobPath(jobId));

    public IReadOnlyList<string> CleanupInterruptedBackups(IEnumerable<BackupJob> jobs)
    {
        var warnings = new List<string>();
        var destinations = jobs
            .SelectMany(job => job.BackupDestinations)
            .Where(destination => !string.IsNullOrWhiteSpace(destination))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var destination in destinations)
        {
            if (!Directory.Exists(destination))
            {
                continue;
            }

            try
            {
                foreach (var path in Directory.EnumerateFiles(
                             destination,
                             "*.tmp",
                             SearchOption.TopDirectoryOnly))
                {
                    if (!IsInterruptedBackupTemporaryFile(path))
                    {
                        continue;
                    }

                    try
                    {
                        using var stream = new FileStream(
                            path,
                            FileMode.Open,
                            FileAccess.ReadWrite,
                            FileShare.None);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException error)
                    {
                        warnings.Add($"{Path.GetFileName(path)}: {error.Message}");
                        continue;
                    }

                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception error) when (
                        error is IOException
                            or UnauthorizedAccessException
                            or System.Security.SecurityException)
                    {
                        warnings.Add($"{Path.GetFileName(path)}: {error.Message}");
                    }
                }
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException)
            {
                warnings.Add($"{destination}: {error.Message}");
            }
        }

        return warnings;
    }

    public BackupArchiveResult CreateBackupArchive(
        BackupJob job,
        bool isAutomatic,
        IProgress<BackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (job.BackupSlots < BackupJob.MinimumBackupSlots
            || job.BackupSlots > BackupJob.MaximumBackupSlots)
        {
            throw new InvalidDataException(
                $"Backup slots must be between {BackupJob.MinimumBackupSlots} "
                + $"and {BackupJob.MaximumBackupSlots}.");
        }

        if (!IsSupportedArchiveFormat(job.ArchiveFormat))
        {
            throw new InvalidDataException("The job has an unsupported archive format.");
        }

        if (string.IsNullOrWhiteSpace(job.Source) || !SourceExists(job.Source, job.SourceIsFile))
        {
            var sourceType = job.SourceIsFile ? "file" : "folder";
            throw new InvalidDataException($"The source {sourceType} does not exist.");
        }

        if (string.IsNullOrWhiteSpace(job.Destination))
        {
            throw new InvalidDataException("Choose a backup location.");
        }

        if (job.AdditionalDestinations is null)
        {
            throw new InvalidDataException("The additional backup locations are invalid.");
        }

        var source = job.Source;
        string[] destinations;
        try
        {
            source = Path.GetFullPath(source);
            destinations = NormalizeDestinationPaths(job.Destination, job.AdditionalDestinations);
        }
        catch (Exception error) when (
            error is ArgumentException
                or IOException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            throw new InvalidDataException("A source or backup location path is not valid.", error);
        }

        if (!job.SourceIsFile)
        {
            foreach (var destination in destinations)
            {
                if (IsInsideDirectory(source, destination))
                {
                    throw new InvalidDataException(
                        $"The backup location '{destination}' cannot be inside the source folder.");
                }
            }
        }

        progress?.Report(new BackupProgress(0, 0, "Scanning source files..."));
        var sourceFiles = CollectSourceFiles(source, job.SourceIsFile, cancellationToken);
        var totalBytes = sourceFiles.Aggregate(
            0L,
            (total, file) => checked(total + file.Length));

        foreach (var destination in destinations)
        {
            try
            {
                Directory.CreateDirectory(destination);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException
                    or System.Security.SecurityException)
            {
                throw new IOException(
                    $"Could not access backup location '{destination}': {error.Message}",
                    error);
            }
        }

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeJobName = new string(job.Name
            .Select(character => invalidCharacters.Contains(character) ? '_' : character)
            .ToArray());
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);
        var backupType = isAutomatic ? "auto" : "manual";
        var fileStem = $"{backupType}-{safeJobName}-{timestamp}";
        var archiveExtension = GetArchiveExtension(job.ArchiveFormat);
        var suffix = 1;
        var archivePaths = destinations
            .Select(destination => Path.Combine(destination, $"{fileStem}{archiveExtension}"))
            .ToArray();
        while (archivePaths.Any(File.Exists))
        {
            var suffixText = $"-{++suffix}";
            archivePaths = destinations
                .Select(destination => Path.Combine(destination, $"{fileStem}{suffixText}{archiveExtension}"))
                .ToArray();
        }

        var temporaryPaths = destinations
            .Select(destination => Path.Combine(destination, $".{Guid.NewGuid():N}.tmp"))
            .ToArray();
        var committedPaths = new List<string>();
        var archivePassword = UnprotectArchivePassword(job.ArchivePasswordProtected);
        try
        {
            if (job.ArchiveFormat == BackupJob.ZipArchiveFormat)
            {
                WriteZipArchive(
                    temporaryPaths[0],
                    source,
                    job.SourceIsFile,
                    sourceFiles,
                    totalBytes,
                    progress,
                    cancellationToken,
                    archivePassword);
            }
            else
            {
                WriteSevenZipArchive(
                    temporaryPaths[0],
                    source,
                    job.SourceIsFile,
                    sourceFiles,
                    totalBytes,
                    progress,
                    cancellationToken,
                    archivePassword);
            }

            for (var index = 1; index < destinations.Length; index++)
            {
                try
                {
                    CopyArchiveWithCancellation(
                        temporaryPaths[0],
                        temporaryPaths[index],
                        progress,
                        cancellationToken);
                }
                catch (Exception error) when (
                    error is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
                        or System.Security.SecurityException)
                {
                    throw new IOException(
                        $"Could not stage the backup in '{destinations[index]}': {error.Message}",
                        error);
                }
            }

            for (var index = 0; index < archivePaths.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPaths[index], archivePaths[index]);
                committedPaths.Add(archivePaths[index]);
            }
        }
        catch (OperationCanceledException error)
        {
            var rollbackWarnings = RollbackCommittedArchives(committedPaths);
            if (rollbackWarnings.Count > 0)
            {
                throw new IOException(
                    $"The backup was cancelled, but partial archives could not be removed: "
                    + string.Join("; ", rollbackWarnings),
                    error);
            }

            throw;
        }
        catch (ZipException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "The backup was cancelled while finalizing the ZIP archive.",
                error,
                cancellationToken);
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            var rollbackWarnings = RollbackCommittedArchives(committedPaths);
            var rollbackDetails = rollbackWarnings.Count == 0
                ? ""
                : $" Could not remove partial archive(s): {string.Join("; ", rollbackWarnings)}";
            throw new IOException(
                $"Could not write the backup to every configured location: {error.Message}{rollbackDetails}",
                error);
        }
        finally
        {
            foreach (var temporaryPath in temporaryPaths)
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        var deletedArchives = new List<string>();
        var retentionWarnings = new List<string>();
        for (var index = 0; index < destinations.Length; index++)
        {
            var cleanupResult = PruneBackupArchives(
                destinations[index],
                safeJobName,
                job.BackupSlots,
                archivePaths[index]);
            deletedArchives.AddRange(cleanupResult.DeletedArchives);
            retentionWarnings.AddRange(cleanupResult.Warnings);
        }

        return new BackupArchiveResult(
            archivePaths,
            deletedArchives,
            retentionWarnings);
    }

    private static void CopyArchiveWithCancellation(
        string sourcePath,
        string destinationPath,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.SequentialScan);
        using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        var totalBytes = source.Length;
        var processedBytes = 0L;
        var lastProgressAt = Stopwatch.GetTimestamp();
        var currentFile = $"Copying archive to {Path.GetDirectoryName(destinationPath)}";
        int bytesRead;
        while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            destination.Write(buffer, 0, bytesRead);
            processedBytes = checked(processedBytes + bytesRead);
            if (Stopwatch.GetElapsedTime(lastProgressAt) >= TimeSpan.FromMilliseconds(150))
            {
                progress?.Report(new BackupProgress(processedBytes, totalBytes, currentFile));
                lastProgressAt = Stopwatch.GetTimestamp();
            }
        }

        progress?.Report(new BackupProgress(processedBytes, totalBytes, currentFile));
    }

    private static List<string> RollbackCommittedArchives(IEnumerable<string> paths)
    {
        var warnings = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException)
            {
                warnings.Add($"{path}: {error.Message}");
            }
        }

        return warnings;
    }

    private static void WriteZipArchive(
        string temporaryPath,
        string source,
        bool sourceIsFile,
        IReadOnlyList<BackupSourceFile> sourceFiles,
        long totalBytes,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken,
        string? password)
    {
        using var archiveStream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var archive = new ZipOutputStream(archiveStream)
        {
            IsStreamOwner = false,
        };
        archive.SetLevel(9);
        if (!string.IsNullOrEmpty(password))
        {
            archive.Password = password;
        }

        var buffer = new byte[1024 * 1024];
        var processedBytes = 0L;
        var lastProgressAt = Stopwatch.GetTimestamp();
        var sourceDirectoryName = Path.GetFileName(source);
        for (var index = 0; index < sourceFiles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceFile = sourceFiles[index];
            var entryName = GetArchiveEntryName(source, sourceIsFile, sourceFile.Path, sourceDirectoryName);
            var entry = new ZipEntry(entryName)
            {
                DateTime = File.GetLastWriteTime(sourceFile.Path),
                Size = sourceFile.Length,
                AESKeySize = string.IsNullOrEmpty(password) ? 0 : 256,
            };
            archive.PutNextEntry(entry);
            using var input = new FileStream(
                sourceFile.Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                buffer.Length,
                FileOptions.SequentialScan);
            int bytesRead;
            while ((bytesRead = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                archive.Write(buffer, 0, bytesRead);
                processedBytes = checked(processedBytes + bytesRead);
                if (Stopwatch.GetElapsedTime(lastProgressAt) >= TimeSpan.FromMilliseconds(150))
                {
                    progress?.Report(new BackupProgress(
                        processedBytes,
                        totalBytes,
                        Path.GetFileName(sourceFile.Path)));
                    lastProgressAt = Stopwatch.GetTimestamp();
                }
            }
            archive.CloseEntry();

            if (Stopwatch.GetElapsedTime(lastProgressAt) >= TimeSpan.FromMilliseconds(150)
                || index == sourceFiles.Count - 1)
            {
                progress?.Report(new BackupProgress(
                    processedBytes,
                    totalBytes,
                    Path.GetFileName(sourceFile.Path)));
                lastProgressAt = Stopwatch.GetTimestamp();
            }
        }

        progress?.Report(new BackupProgress(totalBytes, totalBytes, "Finalizing backup archive..."));
    }

    private static void WriteSevenZipArchive(
        string temporaryPath,
        string source,
        bool sourceIsFile,
        IReadOnlyList<BackupSourceFile> sourceFiles,
        long totalBytes,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken,
        string? password)
    {
        using var archiveStream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var writer = WriterFactory.OpenWriter(
            archiveStream,
            ArchiveType.SevenZip,
            new SevenZipWriterOptions(CompressionType.LZMA2)
            {
                CompressHeader = true,
                Password = password,
                EncryptHeader = !string.IsNullOrEmpty(password),
            });

        var sourceDirectoryName = Path.GetFileName(source);
        var processedBytes = 0L;
        var lastProgressAt = Stopwatch.GetTimestamp();
        void ReportProgress(string currentFile, bool force)
        {
            if (!force && Stopwatch.GetElapsedTime(lastProgressAt) < TimeSpan.FromMilliseconds(150))
            {
                return;
            }

            progress?.Report(new BackupProgress(processedBytes, totalBytes, currentFile));
            lastProgressAt = Stopwatch.GetTimestamp();
        }

        for (var index = 0; index < sourceFiles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceFile = sourceFiles[index];
            var currentFile = Path.GetFileName(sourceFile.Path);
            var entryName = GetArchiveEntryName(source, sourceIsFile, sourceFile.Path, sourceDirectoryName);
            using var input = new FileStream(
                sourceFile.Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1024 * 1024,
                FileOptions.SequentialScan);
            using var progressInput = new ProgressReadStream(input, cancellationToken, bytesRead =>
            {
                processedBytes = checked(processedBytes + bytesRead);
                ReportProgress(currentFile, force: false);
            });
            writer.Write(entryName, progressInput, File.GetLastWriteTime(sourceFile.Path));
            ReportProgress(currentFile, force: index == sourceFiles.Count - 1);
        }

        progress?.Report(new BackupProgress(totalBytes, totalBytes, "Finalizing backup archive..."));
    }

    private static string GetArchiveEntryName(
        string source,
        bool sourceIsFile,
        string sourceFilePath,
        string sourceDirectoryName)
    {
        var entryName = sourceIsFile
            ? Path.GetFileName(sourceFilePath)
            : Path.Combine(sourceDirectoryName, Path.GetRelativePath(source, sourceFilePath));
        return entryName
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
    }

    private static List<BackupSourceFile> CollectSourceFiles(
        string source,
        bool sourceIsFile,
        CancellationToken cancellationToken)
    {
        var files = new List<BackupSourceFile>();
        if (sourceIsFile)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new FileInfo(source);
            files.Add(new BackupSourceFile(file.FullName, file.Length));
            return files;
        }

        foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new FileInfo(path);
            files.Add(new BackupSourceFile(file.FullName, file.Length));
        }

        return files;
    }

    private sealed record BackupSourceFile(string Path, long Length);

    private static RetentionCleanupResult PruneBackupArchives(
        string destination,
        string safeJobName,
        int backupSlots,
        string currentArchivePath)
    {
        var backups = new List<ExistingBackup>();
        try
        {
            foreach (var extension in new[] { ".zip", ".7z" })
            {
                foreach (var path in Directory.EnumerateFiles(destination, $"*{extension}"))
                {
                    if (!TryGetArchiveTimestamp(path, safeJobName, out var timestamp))
                    {
                        continue;
                    }

                    backups.Add(new ExistingBackup(
                        path,
                        timestamp,
                        File.GetLastWriteTimeUtc(path)));
                }
            }
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException)
        {
            return new RetentionCleanupResult(
                [],
                [$"Could not inspect old backups: {error.Message}"]);
        }

        var warnings = new List<string>();
        var deletedArchives = new List<string>();
        var remaining = backups.Count;
        foreach (var backup in backups
                     .OrderBy(item => item.Timestamp)
                     .ThenBy(item => item.LastWriteUtc)
                     .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (remaining <= backupSlots)
            {
                break;
            }

            if (string.Equals(
                    backup.Path,
                    currentArchivePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(backup.Path);
                deletedArchives.Add(backup.Path);
                remaining--;
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException)
            {
                warnings.Add($"Could not remove old backup {Path.GetFileName(backup.Path)}: {error.Message}");
            }
        }

        return new RetentionCleanupResult(deletedArchives, warnings);
    }

    private static bool TryGetArchiveTimestamp(
        string path,
        string safeJobName,
        out DateTime timestamp)
    {
        timestamp = default;
        var stem = Path.GetFileNameWithoutExtension(path);
        foreach (var backupType in new[] { "auto", "manual" })
        {
            var prefix = $"{backupType}-{safeJobName}-";
            if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var timestampAndSuffix = stem[prefix.Length..];
            const int timestampLength = 19;
            if (timestampAndSuffix.Length < timestampLength
                || !DateTime.TryParseExact(
                    timestampAndSuffix[..timestampLength],
                    "yyyy-MM-dd-HH-mm-ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out timestamp))
            {
                return false;
            }

            var suffix = timestampAndSuffix[timestampLength..];
            return suffix.Length == 0
                || (suffix.StartsWith("-", StringComparison.Ordinal)
                    && int.TryParse(
                        suffix[1..],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var collisionNumber)
                    && collisionNumber > 1);
        }

        return false;
    }

    private sealed record ExistingBackup(string Path, DateTime Timestamp, DateTime LastWriteUtc);
    private sealed record RetentionCleanupResult(
        IReadOnlyList<string> DeletedArchives,
        IReadOnlyList<string> Warnings);

    private sealed class ProgressReadStream(
        Stream innerStream,
        CancellationToken cancellationToken,
        Action<int> onBytesRead) : Stream
    {
        public override bool CanRead => innerStream.CanRead;
        public override bool CanSeek => innerStream.CanSeek;
        public override bool CanWrite => false;
        public override long Length => innerStream.Length;

        public override long Position
        {
            get => innerStream.Position;
            set => innerStream.Position = value;
        }

        public override void Flush() => innerStream.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytesRead = innerStream.Read(buffer, offset, count);
            if (bytesRead > 0)
            {
                onBytesRead(bytesRead);
            }

            return bytesRead;
        }

        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytesRead = innerStream.Read(buffer);
            if (bytesRead > 0)
            {
                onBytesRead(bytesRead);
            }

            return bytesRead;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            innerStream.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private static bool IsSupportedArchiveFormat(string? archiveFormat) =>
        archiveFormat is BackupJob.ZipArchiveFormat or BackupJob.SevenZipArchiveFormat;

    private static string GetArchiveExtension(string archiveFormat) =>
        archiveFormat == BackupJob.SevenZipArchiveFormat ? ".7z" : ".zip";

    private static bool IsInterruptedBackupTemporaryFile(string path)
    {
        var fileName = Path.GetFileName(path);
        return fileName.Length == 37
            && fileName[0] == '.'
            && fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(fileName.Substring(1, 32), "N", out _);
    }

    public void SetArchivePassword(BackupJob job, string? password)
    {
        job.ArchivePasswordProtected = string.IsNullOrEmpty(password)
            ? null
            : ProtectArchivePassword(password);
        SaveJob(job);
    }

    public void UpdateJob(
        BackupJob job,
        string name,
        string source,
        string destination,
        bool sourceIsFile,
        string archiveFormat,
        string? archivePassword = null,
        bool removeArchivePassword = false,
        IReadOnlyList<string>? additionalDestinations = null)
    {
        name = name.Trim();
        source = source.Trim();
        destination = destination.Trim();
        if (name.Length < BackupJob.MinimumNameLength
            || name.Length > BackupJob.MaximumNameLength)
        {
            throw new InvalidDataException(
                $"Job names must be between {BackupJob.MinimumNameLength} and "
                + $"{BackupJob.MaximumNameLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(source) || !SourceExists(source, sourceIsFile))
        {
            var sourceType = sourceIsFile ? "file" : "folder";
            throw new InvalidDataException($"Choose an existing source {sourceType}.");
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            throw new InvalidDataException("Choose a backup location.");
        }

        string[] destinationPaths;
        try
        {
            destinationPaths = NormalizeDestinationPaths(destination, additionalDestinations);
        }
        catch (Exception error) when (
            error is ArgumentException
                or IOException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            throw new InvalidDataException($"The backup locations are invalid: {error.Message}", error);
        }

        EnsureDestinationsOutsideSource(source, sourceIsFile, destinationPaths);

        if (!IsSupportedArchiveFormat(archiveFormat))
        {
            throw new InvalidDataException("Choose ZIP or 7z as the archive format.");
        }

        try
        {
            foreach (var destinationPath in destinationPaths)
            {
                Directory.CreateDirectory(destinationPath);
            }
        }
        catch (Exception error) when (
            error is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidDataException("The backup location is not a valid folder path.", error);
        }

        job.Name = name;
        job.Source = source;
        job.SourceIsFile = sourceIsFile;
        job.Destination = destinationPaths[0];
        job.AdditionalDestinations = destinationPaths.Skip(1).ToList();
        job.ArchiveFormat = archiveFormat;
        if (removeArchivePassword)
        {
            job.ArchivePasswordProtected = null;
        }
        else if (!string.IsNullOrEmpty(archivePassword))
        {
            job.ArchivePasswordProtected =
                ProtectArchivePassword(archivePassword);
        }
        SaveJob(job);
    }

    public void DeleteJob(BackupJob job)
    {
        var jobId = job.Id;
        var jobPath = GetJobPath(jobId);
        if (!File.Exists(jobPath))
        {
            throw new InvalidDataException("The backup job no longer exists.");
        }

        File.Delete(jobPath);
        try
        {
            RecordLog(jobId, $"{job.Name}: Job deleted");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new IOException(
                $"The job was deleted, but its deletion event could not be saved: {error.Message}",
                error);
        }
    }

    public List<(string JobId, JobLogEntry Entry)> LoadAllLogs()
    {
        if (!Directory.Exists(_logsDirectory))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(_logsDirectory, "*.json")
            .SelectMany(path =>
            {
                var jobId = Path.GetFileNameWithoutExtension(path);
                return LoadLogs(jobId).Select(entry => (JobId: jobId, Entry: entry));
            })
            .ToList();
    }

    public void ClearLogs(string? jobId = null)
    {
        if (jobId is not null)
        {
            AtomicJsonFile.Write(GetLogPath(jobId), Array.Empty<JobLogEntry>());
            return;
        }

        if (!Directory.Exists(_logsDirectory))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(_logsDirectory, "*.json"))
        {
            AtomicJsonFile.Write(path, Array.Empty<JobLogEntry>());
        }
    }

    public BackupJob CreateJob(
        string name,
        string source,
        string destination,
        int backupSlots = BackupJob.DefaultBackupSlots,
        BackupSchedule? defaultSchedule = null,
        bool sourceIsFile = false,
        string archiveFormat = BackupJob.ZipArchiveFormat,
        string? archivePassword = null,
        IReadOnlyList<string>? additionalDestinations = null)
    {
        name = name.Trim();
        source = source.Trim();
        destination = destination.Trim();
        if (backupSlots < BackupJob.MinimumBackupSlots
            || backupSlots > BackupJob.MaximumBackupSlots)
        {
            throw new InvalidDataException(
                $"Backup slots must be between {BackupJob.MinimumBackupSlots} "
                + $"and {BackupJob.MaximumBackupSlots}.");
        }

        defaultSchedule ??= new BackupSchedule();
        if (defaultSchedule.Days < 0
            || defaultSchedule.Days > BackupSchedule.MaximumDays
            || defaultSchedule.Hours < 0
            || defaultSchedule.Hours > 23
            || defaultSchedule.Minutes < 0
            || defaultSchedule.Minutes > 59)
        {
            throw new InvalidDataException("The default backup schedule is invalid.");
        }

        if (name.Length < BackupJob.MinimumNameLength
            || name.Length > BackupJob.MaximumNameLength)
        {
            throw new InvalidDataException(
                $"Job names must be between {BackupJob.MinimumNameLength} and "
                + $"{BackupJob.MaximumNameLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(source)
            || string.IsNullOrWhiteSpace(destination))
        {
            throw new InvalidDataException("Choose a source and backup location.");
        }

        string[] destinationPaths;
        try
        {
            destinationPaths = NormalizeDestinationPaths(destination, additionalDestinations);
        }
        catch (Exception error) when (
            error is ArgumentException
                or IOException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            throw new InvalidDataException($"The backup locations are invalid: {error.Message}", error);
        }

        if (!IsSupportedArchiveFormat(archiveFormat))
        {
            throw new InvalidDataException("Choose ZIP or 7z as the archive format.");
        }

        if (!SourceExists(source, sourceIsFile))
        {
            var sourceType = sourceIsFile ? "file" : "folder";
            throw new InvalidDataException($"The source {sourceType} does not exist.");
        }

        EnsureDestinationsOutsideSource(source, sourceIsFile, destinationPaths);

        try
        {
            foreach (var destinationPath in destinationPaths)
            {
                Directory.CreateDirectory(destinationPath);
            }
        }
        catch (Exception error) when (
            error is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidDataException("The backup location is not a valid folder path.", error);
        }

        var job = new BackupJob
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Source = source,
            SourceIsFile = sourceIsFile,
            ArchiveFormat = archiveFormat,
            ArchivePasswordProtected = string.IsNullOrEmpty(archivePassword)
                ? null
                : ProtectArchivePassword(archivePassword),
            Destination = destinationPaths[0],
            AdditionalDestinations = destinationPaths.Skip(1).ToList(),
            BackupSlots = backupSlots,
            Schedule = CreateInitialSchedule(defaultSchedule),
            CreatedAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
        };
        SaveJob(job);
        try
        {
            RecordLog(job.Id, "Backup job created.");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            try
            {
                File.Delete(GetJobPath(job.Id));
            }
            catch (Exception cleanupError) when (
                cleanupError is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"Could not save the initial log ({error.Message}); "
                    + $"the incomplete job file could not be removed ({cleanupError.Message}).",
                    cleanupError);
            }

            throw;
        }

        return job;
    }

    private static BackupSchedule CreateInitialSchedule(BackupSchedule defaultSchedule)
    {
        var enabled = defaultSchedule.Days > 0
            || defaultSchedule.Hours > 0
            || defaultSchedule.Minutes > 0;
        return new BackupSchedule
        {
            Enabled = enabled,
            Days = defaultSchedule.Days,
            Hours = defaultSchedule.Hours,
            Minutes = defaultSchedule.Minutes,
            NextRunAt = enabled
                ? DateTimeOffset.Now
                    .Add(defaultSchedule.Interval)
                    .ToString("O", CultureInfo.InvariantCulture)
                : null,
        };
    }

    private static bool SourceExists(string source, bool sourceIsFile) =>
        sourceIsFile ? File.Exists(source) : Directory.Exists(source);

    private static string[] NormalizeDestinationPaths(
        string destination,
        IEnumerable<string>? additionalDestinations)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            throw new InvalidDataException("Choose a backup location.");
        }

        var paths = new List<string>();
        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in new[] { destination }.Concat(additionalDestinations ?? []))
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                throw new InvalidDataException("Every backup location must have a folder path.");
            }

            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
            if (!uniquePaths.Add(fullPath))
            {
                throw new InvalidDataException($"The backup location '{fullPath}' is listed more than once.");
            }

            paths.Add(fullPath);
        }

        return paths.ToArray();
    }

    private static bool IsInsideDirectory(string directory, string path)
    {
        var relativePath = Path.GetRelativePath(directory, path);
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal)
                && !relativePath.StartsWith(
                    $"..{Path.AltDirectorySeparatorChar}",
                    StringComparison.Ordinal));
    }

    private static void EnsureDestinationsOutsideSource(
        string source,
        bool sourceIsFile,
        IEnumerable<string> destinations)
    {
        if (sourceIsFile)
        {
            return;
        }

        var sourcePath = Path.GetFullPath(source);
        foreach (var destination in destinations)
        {
            if (IsInsideDirectory(sourcePath, destination))
            {
                throw new InvalidDataException(
                    $"The backup location '{destination}' cannot be inside the source folder.");
            }
        }
    }

    private static string ProtectArchivePassword(string password)
    {
        var protectedBytes = ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes(password),
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string? UnprotectArchivePassword(string? protectedPassword)
    {
        if (string.IsNullOrWhiteSpace(protectedPassword))
        {
            return null;
        }

        try
        {
            var passwordBytes = ProtectedData.Unprotect(
                Convert.FromBase64String(protectedPassword),
                optionalEntropy: null,
                DataProtectionScope.CurrentUser);
            return System.Text.Encoding.UTF8.GetString(passwordBytes);
        }
        catch (Exception error) when (
            error is System.Security.Cryptography.CryptographicException
                or FormatException
                or ArgumentException)
        {
            throw new InvalidDataException(
                "The protected archive password could not be read.",
                error);
        }
    }

    public void SaveJob(BackupJob job)
    {
        var path = GetJobPath(job.Id);
        ValidateJob(job, path);
        AtomicJsonFile.Write(path, job);
    }

    public List<JobLogEntry> LoadLogs(string jobId)
    {
        var path = GetLogPath(jobId);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return AtomicJsonFile.Read<List<JobLogEntry>>(path)
                ?? throw new InvalidDataException($"{Path.GetFileName(path)} must contain a JSON array.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} contains invalid JSON: {error.Message}",
                error);
        }
    }

    public void RecordLog(string jobId, string message)
    {
        var logs = LoadLogs(jobId);
        logs.Add(new JobLogEntry
        {
            Timestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Message = message,
        });
        AtomicJsonFile.Write(GetLogPath(jobId), logs);
    }

    private BackupJob ReadJob(string path)
    {
        BackupJob job;
        bool hasLegacyLogs;
        bool hasLegacySchedule;
        List<JobLogEntry>? legacyLogs = null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            hasLegacyLogs = false;
            hasLegacySchedule = false;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("logs", out var logsElement))
            {
                hasLegacyLogs = true;
                legacyLogs = logsElement.Deserialize<List<JobLogEntry>>()
                    ?? throw new InvalidDataException($"{Path.GetFileName(path)} contains invalid logs.");
            }

            JsonElement legacySchedule = default;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("schedule", out var scheduleElement)
                && scheduleElement.ValueKind == JsonValueKind.Object
                && scheduleElement.TryGetProperty("frequency", out _))
            {
                hasLegacySchedule = true;
                legacySchedule = scheduleElement;
            }

            job = JsonSerializer.Deserialize<BackupJob>(root.GetRawText())
                ?? throw new InvalidDataException($"{Path.GetFileName(path)} must contain a JSON object.");
            if (hasLegacySchedule)
            {
                job.Schedule = MigrateLegacySchedule(legacySchedule);
            }
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} contains invalid JSON: {error.Message}",
                error);
        }

        ValidateJob(job, path);
        if (hasLegacyLogs && legacyLogs is not null)
        {
            MergeLegacyLogs(job.Id, legacyLogs);
        }

        if (hasLegacyLogs || hasLegacySchedule)
        {
            SaveJob(job);
        }

        return job;
    }

    private static BackupSchedule MigrateLegacySchedule(JsonElement legacySchedule)
    {
        var frequencyElement = legacySchedule.GetProperty("frequency");
        if (frequencyElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("A backup job has an invalid legacy schedule.");
        }

        var frequency = frequencyElement.GetString();
        return frequency switch
        {
            "Manual" => new BackupSchedule(),
            "Daily" => new BackupSchedule { Enabled = true, Days = 1 },
            "Weekly" => new BackupSchedule { Enabled = true, Days = 7 },
            _ => throw new InvalidDataException("A backup job has an unsupported legacy schedule."),
        };
    }

    private void MergeLegacyLogs(string jobId, IReadOnlyCollection<JobLogEntry> legacyLogs)
    {
        if (legacyLogs.Count == 0)
        {
            return;
        }

        var currentLogs = LoadLogs(jobId);
        var existingEntries = currentLogs
            .Select(log => $"{log.Timestamp}\0{log.Message}")
            .ToHashSet(StringComparer.Ordinal);
        foreach (var log in legacyLogs)
        {
            if (existingEntries.Add($"{log.Timestamp}\0{log.Message}"))
            {
                currentLogs.Add(log);
            }
        }

        AtomicJsonFile.Write(GetLogPath(jobId), currentLogs);
    }

    private void ValidateJob(BackupJob job, string expectedPath)
    {
        if (!Guid.TryParseExact(job.Id, "N", out var parsedId)
            || !string.Equals(
                parsedId.ToString("N"),
                job.Id,
                StringComparison.Ordinal)
            || !string.Equals(
                Path.GetFileNameWithoutExtension(expectedPath),
                job.Id,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} does not match its job ID.");
        }

        if (string.IsNullOrWhiteSpace(job.Name)
            || string.IsNullOrWhiteSpace(job.Source)
            || string.IsNullOrWhiteSpace(job.Destination)
            || job.AdditionalDestinations is null
            || job.Schedule is null)
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} is missing required job information.");
        }

        try
        {
            _ = NormalizeDestinationPaths(job.Destination, job.AdditionalDestinations);
        }
        catch (Exception error) when (
            error is InvalidDataException
                or ArgumentException
                or IOException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(expectedPath)} has invalid backup locations: {error.Message}",
                error);
        }

        if (!IsSupportedArchiveFormat(job.ArchiveFormat))
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} has an unsupported archive format.");
        }

        if (job.BackupSlots < BackupJob.MinimumBackupSlots
            || job.BackupSlots > BackupJob.MaximumBackupSlots)
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} has an invalid backup slot count.");
        }

        var schedule = job.Schedule;
        if (schedule.Days < 0
            || schedule.Days > BackupSchedule.MaximumDays
            || schedule.Hours < 0
            || schedule.Hours > 23
            || schedule.Minutes < 0
            || schedule.Minutes > 59
            || (schedule.Enabled
                && schedule.Days == 0
                && schedule.Hours == 0
                && schedule.Minutes == 0)
            || (!schedule.Enabled
                && (schedule.Days != 0
                    || schedule.Hours != 0
                    || schedule.Minutes != 0
                    || schedule.NextRunAt is not null))
            || (schedule.NextRunAt is not null
                && !DateTimeOffset.TryParse(
                    schedule.NextRunAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out _)))
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} has an invalid schedule.");
        }
    }

    public sealed record BackupArchiveResult(
        IReadOnlyList<string> ArchivePaths,
        IReadOnlyList<string> DeletedArchives,
        IReadOnlyList<string> RetentionWarnings)
    {
        public string ArchivePath => ArchivePaths[0];
    }

    private string GetJobPath(string jobId)
    {
        if (!Guid.TryParseExact(jobId, "N", out var parsedId)
            || !string.Equals(parsedId.ToString("N"), jobId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The backup job has an invalid ID.");
        }

        return Path.Combine(_jobListDirectory, $"{jobId}.json");
    }

    private string GetLogPath(string jobId)
    {
        _ = GetJobPath(jobId);
        return Path.Combine(_logsDirectory, $"{jobId}.json");
    }
}
