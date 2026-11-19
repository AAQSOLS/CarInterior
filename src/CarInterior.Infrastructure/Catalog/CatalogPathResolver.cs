namespace CarInterior.Infrastructure.Catalog;

public static class CatalogPathResolver
{
    public static string ResolveRepoDataFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "data", fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Could not locate data/{fileName} by walking up from {AppContext.BaseDirectory}");
    }
}