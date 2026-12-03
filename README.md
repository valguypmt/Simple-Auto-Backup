# Simple Auto Backup

> A local Windows desktop app for backing up files and folders to ZIP archives.

## Overview

Simple Auto Backup creates manual or scheduled ZIP backups of selected files and folders. Backups and job settings stay on the user's computer; the app does not upload backup contents to a cloud service.

![Simple Auto Backup application preview](assets/Preview.jpg)

## Features

- **File and folder sources:** Back up one file or an entire folder. A file backup is stored as a single file at the root of the ZIP.
- **Manual and scheduled backups:** Run a backup on demand or set an interval in days, hours, and minutes. Automatic backups run only while the app is running; minimizing to the system tray keeps it running.
- **Live progress and cancel:** See the amount and percentage copied, and cancel a backup. Cancelling removes the unfinished archive.
- **Backup retention:** Keep a configurable number of recent archives for each job.
- **Activity logs:** Review backup results and job changes.

## Built With

- C# and .NET 10
- WPF for the interface
- Windows Forms system tray integration
- ZIP support from the .NET runtime

## Project Structure

```text
.
├── App.xaml / App.xaml.cs                                 # Shared UI resources and application startup
├── SimpleAutoBackup.csproj                                # .NET, WPF, and publish configuration
├── assets/                                                
└── src/                                                   # Application code
    ├── MainWindow.xaml / MainWindow.xaml.cs               # Main window, jobs list, and activity logs
    ├── Models/
    │   └── BackupModels.cs                                # Backup jobs, logs, and settings data
    ├── Services/
    │   ├── AtomicJson.cs                                  # Safe JSON file reads and writes
    │   ├── BackupDataService.cs                           # Backup creation and job data operations
    │   ├── ProjectPaths.cs                                # App data and storage locations
    │   └── SettingsService.cs                             # Loads and saves app settings
    └── Views/
        ├── CreateWindow.xaml / CreateWindow.xaml.cs       # Create and edit backup jobs
        ├── DialogWindow.xaml / DialogWindow.xaml.cs       # Confirmation and message dialogs
        ├── ProgressWindow.xaml / ProgressWindow.xaml.cs   # Backup progress and cancellation
        └── SettingsWindow.xaml / SettingsWindow.xaml.cs   # App settings window

```

## Download and Use

1. Open the repository's [Releases](https://github.com/valguypmt/simple-auto-backup/releases) page.
2. Download `SimpleAutoBackup.exe` for Windows x64.
3. Run the EXE.

Windows may show a SmartScreen warning because the application is not code-signed. Only run it if you trust the source.