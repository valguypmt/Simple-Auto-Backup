using System.Globalization;
using System.Text.Json.Serialization;

namespace SimpleAutoBackup.Models;

public sealed class BackupSchedule
{
    public const int MaximumDays = 999_999;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("days")]
    public int Days { get; set; }

    [JsonPropertyName("hours")]
    public int Hours { get; set; }

    [JsonPropertyName("minutes")]
    public int Minutes { get; set; }

    [JsonPropertyName("next_run_at")]
    public string? NextRunAt { get; set; }

    [JsonPropertyName("paused")]
    public bool IsPaused { get; set; }

    [JsonIgnore]
    public TimeSpan Interval =>
        TimeSpan.FromDays(Days) + TimeSpan.FromHours(Hours) + TimeSpan.FromMinutes(Minutes);
}

public sealed class BackupJob
{
    public const string ZipArchiveFormat = "zip";
    public const string SevenZipArchiveFormat = "7z";
    public const int MinimumNameLength = 3;
    public const int MaximumNameLength = 40;
    public const int MinimumBackupSlots = 1;
    public const int DefaultBackupSlots = 3;
    public const int MaximumBackupSlots = 100;

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "";

    [JsonPropertyName("source_is_file")]
    public bool SourceIsFile { get; set; }

    [JsonPropertyName("archive_format")]
    public string ArchiveFormat { get; set; } = ZipArchiveFormat;

    [JsonPropertyName("archive_password_protected")]
    public string? ArchivePasswordProtected { get; set; }

    [JsonPropertyName("destination")]
    public string Destination { get; set; } = "";

    [JsonPropertyName("additional_destinations")]
    public List<string> AdditionalDestinations { get; set; } = [];

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = "";

    [JsonPropertyName("last_run")]
    public string? LastRun { get; set; }

    [JsonPropertyName("backup_slots")]
    public int BackupSlots { get; set; } = DefaultBackupSlots;

    [JsonPropertyName("schedule")]
    public BackupSchedule Schedule { get; set; } = new();

    [JsonIgnore]
    public IReadOnlyList<string> BackupDestinations =>
        [Destination, .. AdditionalDestinations];

    [JsonIgnore]
    public string NextBackupSummary
    {
        get
        {
            if (Schedule.IsPaused)
            {
                return "Paused";
            }

            if (!Schedule.Enabled)
            {
                return "Manual";
            }

            if (!DateTimeOffset.TryParse(
                    Schedule.NextRunAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var nextRun))
            {
                return "Pending";
            }

            var remaining = nextRun - DateTimeOffset.Now;
            if (remaining <= TimeSpan.Zero)
            {
                return "Due now";
            }

            var days = (int)remaining.TotalDays;
            var countdown = days > 0
                ? $"{days}d {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
                : $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
            return $"In {countdown}";
        }
    }
}

public sealed class JobLogEntry
{
    [JsonPropertyName("timestamp")]
    public string Timestamp { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonIgnore]
    public string DisplayTime =>
        DateTimeOffset.TryParse(
            Timestamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed)
            ? parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : Timestamp.Replace('T', ' ')[..Math.Min(16, Timestamp.Length)];
}

public sealed class AppSettings
{
    public const string EnglishLanguage = "en";
    public const string VietnameseLanguage = "vi";
    public const string SpanishLanguage = "es";
    public const string ChineseLanguage = "zh";

    public const string SystemTheme = "System";
    public const string LightTheme = "Light";
    public const string DarkTheme = "Dark";
    public const string AppTheme = "App";
    public const string TransparentTheme = "Transparent";
    public const string TransparentDarkTheme = "TransparentDark";
    public const string TransparentLightTheme = "TransparentLight";
    public const string SmallWidgetSize = "Small";
    public const string MediumWidgetSize = "Medium";
    public const string LargeWidgetSize = "Large";
    public const string ExtremeWidgetSize = "Extreme";

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = SystemTheme;

    [JsonPropertyName("language")]
    public string Language { get; set; } = EnglishLanguage;

    [JsonPropertyName("start_with_windows")]
    public bool StartWithWindows { get; set; }

    [JsonPropertyName("minimize_on_launch")]
    public bool MinimizeOnLaunch { get; set; }

    [JsonPropertyName("logs_visible")]
    public bool LogsVisible { get; set; } = true;

    [JsonPropertyName("logs_width")]
    public int LogsWidth { get; set; } = 320;

    [JsonPropertyName("default_backup_slots")]
    public int DefaultBackupSlots { get; set; } = BackupJob.DefaultBackupSlots;

    [JsonPropertyName("default_archive_format")]
    public string DefaultArchiveFormat { get; set; } = BackupJob.ZipArchiveFormat;

    [JsonPropertyName("default_schedule_days")]
    public int DefaultScheduleDays { get; set; }

    [JsonPropertyName("default_schedule_hours")]
    public int DefaultScheduleHours { get; set; }

    [JsonPropertyName("default_schedule_minutes")]
    public int DefaultScheduleMinutes { get; set; }

    [JsonPropertyName("minimize_to_tray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("backup_widget_enabled")]
    public bool BackupWidgetEnabled { get; set; } = true;

    [JsonPropertyName("backup_widget_theme")]
    public string BackupWidgetTheme { get; set; } = SystemTheme;

    [JsonPropertyName("backup_widget_size")]
    public string BackupWidgetSize { get; set; } = MediumWidgetSize;

    [JsonPropertyName("backup_widget_opacity")]
    public int BackupWidgetOpacity { get; set; } = 30;

    [JsonPropertyName("backup_widget_app_system_opacity")]
    public int BackupWidgetAppSystemOpacity { get; set; } = 100;

    [JsonPropertyName("backup_widget_click_through")]
    public bool BackupWidgetClickThrough { get; set; }

    [JsonPropertyName("backup_widget_always_on_top")]
    public bool BackupWidgetAlwaysOnTop { get; set; }

    [JsonPropertyName("backup_widget_position_locked")]
    public bool BackupWidgetPositionLocked { get; set; }

    [JsonPropertyName("backup_widget_transparent_appearance")]
    public bool BackupWidgetTransparentAppearance { get; set; }

    [JsonPropertyName("backup_widget_start_position_enabled")]
    public bool BackupWidgetUseSpecificStartPosition { get; set; } = true;

    [JsonPropertyName("backup_widget_left")]
    public double? BackupWidgetLeft { get; set; } = 0;

    [JsonPropertyName("backup_widget_top")]
    public double? BackupWidgetTop { get; set; } = 0;

    [JsonPropertyName("confirm_before_delete")]
    public bool ConfirmBeforeDelete { get; set; } = true;

    [JsonPropertyName("confirm_before_clear_logs")]
    public bool ConfirmBeforeClearLogs { get; set; } = true;

    [JsonPropertyName("confirm_before_pause_resume")]
    public bool ConfirmBeforePauseResume { get; set; } = true;

    public static AppSettings CreateDefault() => new();
}
