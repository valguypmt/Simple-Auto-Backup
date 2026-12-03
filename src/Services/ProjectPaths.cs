namespace SimpleAutoBackup.Services;

public static class ProjectPaths
{
    public static string FindDataRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SimpleAutoBackup.csproj")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("Could not locate the current user's local application data folder.");
        }

        return Path.Combine(localAppData, "SimpleAutoBackup");
    }
}
