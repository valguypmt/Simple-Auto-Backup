namespace SimpleAutoBackup.Services;

public static class PathValidation
{
    public static bool TryGetFullPath(string path, out string fullPath)
    {
        fullPath = "";
        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(path);
            return true;
        }
        catch (Exception error) when (
            error is ArgumentException
                or IOException
                or NotSupportedException
                or System.Security.SecurityException)
        {
            return false;
        }
    }
}
