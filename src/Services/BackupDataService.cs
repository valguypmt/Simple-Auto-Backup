using System.Globalization;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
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

        if (string.IsNullOrWhiteSpace(job.Source) || !SourceExists(job.Source, job.SourceIsFile))
        {
            var sourceType = job.SourceIsFile ? "file" : "folder";
            throw new InvalidDataException($"The source {sourceType} does not exist.");
        }

        if (string.IsNullOrWhiteSpace(job.Destination))
        {
            throw new InvalidDataException("Choose a backup location.");
        }

        var source = job.Source;
        var destination = job.Destination;
        try
        {
            source = Path.GetFullPath(source);
            destination = Path.GetFullPath(destination);
        }
        catch (Exception error) when (
            error is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidDataException("A source or backup location path is not valid.", error);
        }

        if (!job.SourceIsFile)
        {
            var relativeDestination = Path.GetRelativePath(source, destination);
            var destinationIsInsideSource = relativeDestination == "."
                || (!Path.IsPathRooted(relativeDestination)
                    && relativeDestination != ".."
                    && !relativeDestination.StartsWith(
                        $"..{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal)
                    && !relativeDestination.StartsWith(
                        $"..{Path.AltDirectorySeparatorChar}",
                        StringComparison.Ordinal));
            if (destinationIsInsideSource)
            {
                throw new InvalidDataException("The backup location cannot be inside the source folder.");
            }
        }

        progress?.Report(new BackupProgress(0, 0, "Scanning source files..."));
        var sourceFiles = CollectSourceFiles(source, job.SourceIsFile, cancellationToken);
        var totalBytes = sourceFiles.Aggregate(
            0L,
            (total, file) => checked(total + file.Length));

        Directory.CreateDirectory(destination);

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeJobName = new string(job.Name
            .Select(character => invalidCharacters.Contains(character) ? '_' : character)
            .ToArray());
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);
        var backupType = isAutomatic ? "auto" : "manual";
        var fileStem = $"{backupType}-{safeJobName}-{timestamp}";
        var archivePath = Path.Combine(destination, $"{fileStem}.zip");
        var suffix = 2;
        while (File.Exists(archivePath))
        {
            archivePath = Path.Combine(destination, $"{fileStem}-{suffix++}.zip");
        }

        var temporaryPath = Path.Combine(destination, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
            {
                var buffer = new byte[1024 * 1024];
                var processedBytes = 0L;
                var lastProgressAt = Stopwatch.GetTimestamp();
                var sourceDirectoryName = Path.GetFileName(source);
                for (var index = 0; index < sourceFiles.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sourceFile = sourceFiles[index];
                    var entryName = job.SourceIsFile
                        ? Path.GetFileName(sourceFile.Path)
                        : Path.Combine(
                            sourceDirectoryName,
                            Path.GetRelativePath(source, sourceFile.Path));
                    entryName = entryName
                        .Replace(Path.DirectorySeparatorChar, '/')
                        .Replace(Path.AltDirectorySeparatorChar, '/');

                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(File.GetLastWriteTime(sourceFile.Path));
                    entry.ExternalAttributes = (int)File.GetAttributes(sourceFile.Path);
                    using var input = new FileStream(
                        sourceFile.Path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        buffer.Length,
                        FileOptions.SequentialScan);
                    using var output = entry.Open();
                    int bytesRead;
                    while ((bytesRead = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, bytesRead);
                        processedBytes = checked(processedBytes + bytesRead);
                        if (Stopwatch.GetElapsedTime(lastProgressAt)
                            >= TimeSpan.FromMilliseconds(150))
                        {
                            progress?.Report(new BackupProgress(
                                processedBytes,
                                totalBytes,
                                Path.GetFileName(sourceFile.Path)));
                            lastProgressAt = Stopwatch.GetTimestamp();
                        }
                    }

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

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, archivePath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        var cleanupResult = PruneBackupArchives(
            destination,
            safeJobName,
            job.BackupSlots,
            archivePath);
        return new BackupArchiveResult(
            archivePath,
            cleanupResult.DeletedArchives,
            cleanupResult.Warnings);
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
            foreach (var path in Directory.EnumerateFiles(destination, "*.zip"))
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

    public void UpdateJob(
        BackupJob job,
        string name,
        string source,
        string destination,
        bool sourceIsFile)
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

        try
        {
            Directory.CreateDirectory(destination);
        }
        catch (Exception error) when (
            error is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidDataException("The backup location is not a valid folder path.", error);
        }

        job.Name = name;
        job.Source = source;
        job.SourceIsFile = sourceIsFile;
        job.Destination = destination;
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
        bool sourceIsFile = false)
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

        if (!SourceExists(source, sourceIsFile))
        {
            var sourceType = sourceIsFile ? "file" : "folder";
            throw new InvalidDataException($"The source {sourceType} does not exist.");
        }

        try
        {
            Directory.CreateDirectory(destination);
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
            Destination = destination,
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
            || job.Schedule is null)
        {
            throw new InvalidDataException($"{Path.GetFileName(expectedPath)} is missing required job information.");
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
        string ArchivePath,
        IReadOnlyList<string> DeletedArchives,
        IReadOnlyList<string> RetentionWarnings);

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
