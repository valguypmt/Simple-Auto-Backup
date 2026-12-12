using System.Text.Json;
using SimpleAutoBackup.Models;

namespace SimpleAutoBackup.Services;

public sealed class AppSettingsService
{
    private readonly string _settingsPath;

    public AppSettingsService(string dataRoot)
    {
        _settingsPath = Path.Combine(dataRoot, "setting.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return AppSettings.CreateDefault();
        }

        var json = File.ReadAllText(_settingsPath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return AppSettings.CreateDefault();
        }

        AppSettings settings;
        try
        {
            settings = AtomicJsonFile.Read<AppSettings>(_settingsPath)
                ?? throw new InvalidDataException("setting.json must contain a JSON object.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(
                $"setting.json contains invalid JSON: {error.Message}",
                error);
        }

        if (settings.BackupWidgetTheme == AppSettings.TransparentTheme
            || settings.BackupWidgetTransparentAppearance)
        {
            settings.BackupWidgetTheme = AppSettings.TransparentDarkTheme;
            settings.BackupWidgetTransparentAppearance = false;
        }
        else if (settings.BackupWidgetTheme == AppSettings.DarkTheme)
        {
            settings.BackupWidgetTheme = AppSettings.TransparentDarkTheme;
        }
        else if (settings.BackupWidgetTheme == AppSettings.LightTheme)
        {
            settings.BackupWidgetTheme = AppSettings.TransparentLightTheme;
        }

        Validate(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Validate(settings);
        AtomicJsonFile.Write(_settingsPath, settings);
    }

    private static void Validate(AppSettings settings)
    {
        if (settings.Theme is not (
                AppSettings.SystemTheme or AppSettings.LightTheme or AppSettings.DarkTheme))
        {
            throw new InvalidDataException("setting.json has an invalid theme value.");
        }

        if (settings.Language is not (
                AppSettings.EnglishLanguage
                or AppSettings.VietnameseLanguage
                or AppSettings.SpanishLanguage
                or AppSettings.ChineseLanguage))
        {
            throw new InvalidDataException("setting.json has an invalid language value.");
        }

        if (settings.BackupWidgetTheme is not (
                AppSettings.AppTheme
                or AppSettings.SystemTheme
                or AppSettings.TransparentDarkTheme
                or AppSettings.TransparentLightTheme))
        {
            throw new InvalidDataException("setting.json has an invalid backup_widget_theme value.");
        }

        if (settings.BackupWidgetSize is not (
                AppSettings.SmallWidgetSize
                or AppSettings.MediumWidgetSize
                or AppSettings.LargeWidgetSize
                or AppSettings.ExtremeWidgetSize))
        {
            throw new InvalidDataException("setting.json has an invalid backup_widget_size value.");
        }

        if (settings.BackupWidgetOpacity is < 10 or > 100)
        {
            throw new InvalidDataException("setting.json has an invalid backup_widget_opacity value.");
        }

        if (settings.BackupWidgetAppSystemOpacity is < 10 or > 100)
        {
            throw new InvalidDataException(
                "setting.json has an invalid backup_widget_app_system_opacity value.");
        }

        if (settings.LogsWidth < 220)
        {
            throw new InvalidDataException("setting.json has an invalid logs_width value.");
        }

        if (settings.DefaultBackupSlots < BackupJob.MinimumBackupSlots
            || settings.DefaultBackupSlots > BackupJob.MaximumBackupSlots)
        {
            throw new InvalidDataException("setting.json has an invalid default_backup_slots value.");
        }

        if (settings.DefaultArchiveFormat is not (
                BackupJob.ZipArchiveFormat or BackupJob.SevenZipArchiveFormat))
        {
            throw new InvalidDataException("setting.json has an invalid default_archive_format value.");
        }

        if (settings.DefaultScheduleDays < 0
            || settings.DefaultScheduleDays > BackupSchedule.MaximumDays
            || settings.DefaultScheduleHours < 0
            || settings.DefaultScheduleHours > 23
            || settings.DefaultScheduleMinutes < 0
            || settings.DefaultScheduleMinutes > 59)
        {
            throw new InvalidDataException("setting.json has an invalid default schedule.");
        }
    }
}
