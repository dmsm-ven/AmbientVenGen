using AmbientVenGen.Core.Composition;
using AmbientVenGen.Core.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AmbientVenGen.Core.Projects;

/// <summary>Saves and loads projects as readable JSON (.afproj).</summary>
public sealed class ProjectFileService
{
    public const string Extension = ".afproj";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Save(string path, ProjectSpec spec)
    {
        using var timing = PerformanceLog.Measure("ProjectFile.Save", $"file={Path.GetFileName(path)} layers={spec.Layers.Count()}");
        string json;
        using (PerformanceLog.Measure("ProjectFile.Serialize"))
            json = JsonSerializer.Serialize(spec, Options);
        using (PerformanceLog.Measure("ProjectFile.WriteToDisk", $"bytes={System.Text.Encoding.UTF8.GetByteCount(json)}"))
            File.WriteAllText(path, json);
    }

    public ProjectSpec Load(string path)
    {
        using var timing = PerformanceLog.Measure("ProjectFile.Load", $"file={Path.GetFileName(path)}");
        string json;
        using (PerformanceLog.Measure("ProjectFile.ReadFromDisk"))
            json = File.ReadAllText(path);
        ProjectSpec? spec;
        using (PerformanceLog.Measure("ProjectFile.Deserialize", $"bytes={System.Text.Encoding.UTF8.GetByteCount(json)}"))
            spec = JsonSerializer.Deserialize<ProjectSpec>(json, Options);

        if (spec is null || spec.Layers is null)
            throw new InvalidDataException("The file does not contain a valid project.");

        if (spec.Version > ProjectSpec.CurrentVersion)
            throw new InvalidDataException("The project was created by a newer version of the program.");

        return spec;
    }
}
