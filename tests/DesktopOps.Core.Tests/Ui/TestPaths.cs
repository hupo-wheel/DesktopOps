namespace DesktopOps.Core.Tests.Ui;

internal static class TestPaths
{
    public static string RepositoryRoot { get; } = FindRepositoryRoot();

    public static string AppSource(string relativePath)
        => Path.Combine(
            RepositoryRoot,
            "src",
            "DesktopOps.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "DesktopOps.App", "App.xaml")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root containing src/DesktopOps.App was not found.");
    }
}
