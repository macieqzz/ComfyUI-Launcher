namespace ComfyLauncher.Services;

internal enum ModelOrganizeMode
{
    BaseModel,
    ModelName
}

internal sealed record ModelOrganizeMove(string Source, string Destination);

internal sealed record ModelOrganizePlan(
    IReadOnlyList<ModelOrganizeMove> Moves,
    int Models,
    int WithoutMetadata,
    int AlreadyOrganized,
    int Conflicts);

internal sealed record ModelOrganizeResult(int Moved, int Failed, int Folders);

internal static class ModelOrganizer
{
    public static ModelOrganizePlan Plan(IEnumerable<ModelCategory> categories, ModelOrganizeMode mode)
    {
        var moves = new List<ModelOrganizeMove>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var models = 0;
        var withoutMetadata = 0;
        var alreadyOrganized = 0;
        var conflicts = 0;

        foreach (var category in categories)
        {
            foreach (var file in category.Files)
            {
                if (sources.Contains(file.FullPath))
                    continue;

                var info = ModelMetadataService.LoadFromSidecar(file.FullPath);
                var stem = Path.GetFileNameWithoutExtension(file.FullPath);
                var modelName = string.IsNullOrWhiteSpace(info?.Name) ? stem : info!.Name!;
                var baseModel = info?.BaseModel;

                var folder = mode == ModelOrganizeMode.ModelName
                    ? ModelMetadataService.SanitizeFileName(modelName)
                    : string.IsNullOrWhiteSpace(baseModel)
                        ? string.Empty
                        : ModelMetadataService.SanitizeFileName(baseModel);
                if (folder.Length == 0)
                {
                    withoutMetadata++;
                    continue;
                }

                if (IsOrganized(file.FullPath, folder, mode))
                {
                    alreadyOrganized++;
                    continue;
                }

                var destinationFolder = Path.Combine(category.Path, folder);
                var planned = new List<ModelOrganizeMove>();
                var conflict = false;
                foreach (var source in GroupFiles(file.FullPath))
                {
                    var destination = Path.Combine(destinationFolder, Path.GetFileName(source));
                    if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.Exists(destination) || !destinations.Add(destination))
                    {
                        conflict = true;
                        break;
                    }

                    planned.Add(new ModelOrganizeMove(source, destination));
                }

                if (conflict)
                {
                    foreach (var move in planned)
                        destinations.Remove(move.Destination);
                    conflicts++;
                    continue;
                }

                moves.AddRange(planned);
                foreach (var move in planned)
                    sources.Add(move.Source);
                models++;
            }
        }

        return new ModelOrganizePlan(moves, models, withoutMetadata, alreadyOrganized, conflicts);
    }

    public static ModelOrganizeResult Apply(ModelOrganizePlan plan)
    {
        var moved = 0;
        var failed = 0;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var move in plan.Moves)
        {
            try
            {
                var folder = Path.GetDirectoryName(move.Destination)!;
                Directory.CreateDirectory(folder);
                File.Move(move.Source, move.Destination);
                moved++;
                folders.Add(folder);
                emptied.Add(Path.GetDirectoryName(move.Source)!);
            }
            catch (IOException)
            {
                failed++;
            }
            catch (UnauthorizedAccessException)
            {
                failed++;
            }
        }

        foreach (var directory in emptied)
        {
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return new ModelOrganizeResult(moved, failed, folders.Count);
    }

    private static bool IsOrganized(string path, string folder, ModelOrganizeMode mode)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(path));
        if (mode == ModelOrganizeMode.BaseModel)
            return string.Equals(parent, folder, StringComparison.OrdinalIgnoreCase);

        return string.Equals(Normalize(parent), Normalize(folder), StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> GroupFiles(string modelPath)
    {
        yield return modelPath;

        var directory = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrEmpty(directory))
            yield break;

        var stem = Path.GetFileNameWithoutExtension(modelPath);
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (string.Equals(path, modelPath, StringComparison.OrdinalIgnoreCase))
                continue;

            var name = Path.GetFileName(path);
            if (name.Length > stem.Length &&
                name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                (name[stem.Length] == '.' || name[stem.Length] == '_'))
                yield return path;
        }
    }

    private static string Normalize(string? name) =>
        name is null ? string.Empty : new string(name.Where(c => c != '_' && !char.IsWhiteSpace(c)).ToArray());
}
