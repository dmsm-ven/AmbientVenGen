using AmbientVenGen.Core.Composition;
using AmbientVenGen.Core.Diagnostics;
using AmbientVenGen.Desktop.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using System.IO;
using System.Windows;

namespace AmbientVenGen.Desktop.ViewModels;

/// <summary>Project files: new, open, save, load and the unsaved-changes check.</summary>
public partial class MainViewModel
{
    // ---------------------------------------------------------------- project files

    [RelayCommand]
    private void NewProject()
    {
        using var timing = PerformanceLog.Measure("Project.NewProject");
        CrashLog.Write("Create New clicked: NewProject entered.");
        try
        {
            CrashLog.Write("NewProject: checking unsaved changes.");
            if (!ConfirmDiscardChanges())
            {
                CrashLog.Write("NewProject: user cancelled the operation.");
                return;
            }

            CrashLog.Write("NewProject: creating empty ProjectSpec.");
            ProjectSpec spec = ProjectSpec.Empty with { Seed = Random.Shared.Next(1, int.MaxValue) };

            CrashLog.Write("NewProject: calling LoadSpec.");
            LoadSpec(spec, null);
            StatusMessage = "New project";
            CrashLog.Write("NewProject: completed successfully.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteException("EXCEPTION IN NewProject", ex);
            throw;
        }
    }

    [RelayCommand]
    private void OpenProject()
    {
        if (!ConfirmDiscardChanges())
            return;

        string? path = _fileDialogService.ChooseProjectToOpen();
        if (path is null)
            return;

        LoadFromPath(path);
    }

    /// <summary>Opens a project from the "Open recent" list.</summary>
    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (string.IsNullOrEmpty(path) || !ConfirmDiscardChanges())
            return;

        if (!File.Exists(path))
        {
            Settings.RemoveRecentProject(path);
            _messageService.ShowError($"The project file does not exist any more:\n{path}");
            return;
        }

        LoadFromPath(path);
    }

    private void LoadFromPath(string path)
    {
        try
        {
            ProjectSpec spec = _projectFileService.Load(path);
            LoadSpec(spec, path);
            StatusMessage = $"Opened {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _messageService.ShowError($"Cannot open the project:\n{ex.Message}");
        }
    }

    [RelayCommand]
    private void SaveProject() => TrySave(saveAs: false);

    [RelayCommand]
    private void SaveProjectAs() => TrySave(saveAs: true);

    private bool TrySave(bool saveAs)
    {
        using var timing = PerformanceLog.Measure("Project.Save", $"saveAs={saveAs}");
        string? path = CurrentFilePath;

        if (saveAs || path is null)
        {
            path = _fileDialogService.ChooseProjectSavePath(ProjectName);
            if (path is null)
                return false;
        }

        try
        {
            using (PerformanceLog.Measure("Project.SerializeAndWrite"))
                _projectFileService.Save(path, Project.ToSpec());
            CurrentFilePath = path;
            Settings.LastProjectPath = path;
            Settings.AddRecentProject(path);
            _savedSnapshot = TakeSnapshot();
            IsDirty = false;
            StatusMessage = $"Saved {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception ex)
        {
            _messageService.ShowError($"Cannot save the project:\n{ex.Message}");
            return false;
        }
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancels.</summary>
    public bool ConfirmDiscardChanges()
    {
        RefreshDirty();
        if (!IsDirty)
            return true;

        return _messageService.AskSaveChanges(ProjectName) switch
        {
            MessageBoxResult.Yes => TrySave(saveAs: false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    /// <summary>Opens a project given by path (started from Explorer by a double click). Errors are shown to the user.</summary>
    public void OpenProjectFile(string path)
    {
        try
        {
            LoadSpec(_projectFileService.Load(path), path);
            StatusMessage = $"Opened {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _messageService.ShowError($"Cannot open the project:\n{ex.Message}");
        }
    }

    /// <summary>True while the start screen (the recent projects as big tiles) is shown instead of the editor.</summary>
    [ObservableProperty]
    private bool _showStartScreen;

    partial void OnShowStartScreenChanged(bool value) =>
        WeakReferenceMessenger.Default.Send(new EditorAvailabilityMessage(!value));

    /// <summary>The recent projects for the start screen, newest first (files that no longer exist are left out).</summary>
    public IReadOnlyList<RecentProjectTile> RecentTiles { get; private set; } = [];

    private static string AgeText(DateTime when)
    {
        int days = (int)Math.Floor((DateTime.Now.Date - when.Date).TotalDays);

        return days switch
        {
            <= 0 => "today",
            1 => "yesterday",
            <= 60 => $"{days} days ago",
            _ => $"{days / 30} months ago"
        };
    }

    // The last project is not loaded at startup any more: the start screen offers a new project and the recent ones instead.
    private void PrepareStartScreen()
    {
        RecentTiles = Settings.RecentProjects
            .Where(File.Exists)
            .Select(path => new RecentProjectTile(
                path,
                Path.GetFileNameWithoutExtension(path),
                Path.GetDirectoryName(path) ?? "",
                Settings.RecentProjectDate(path) is { } date ? $"{date:d MMM yyyy, HH:mm}" : "",
                Settings.RecentProjectDate(path) is { } when ? AgeText(when) : ""))
            .ToList();
        OnPropertyChanged(nameof(RecentTiles));
        ShowStartScreen = true;
    }

    private void LoadSpec(ProjectSpec spec, string? path)
    {
        using var timing = PerformanceLog.Measure("Project.LoadSpec", $"path={(path is null ? "new" : Path.GetFileName(path))} layers={spec.Layers.Count()}");
        string stage = "entered LoadSpec";
        CrashLog.Write($"LoadSpec: started. Path: {path ?? "<new project>"}; duration: {spec.DurationSeconds}; layers: {spec.Layers.Count()}.");

        try
        {
            stage = "hiding start screen";
            ShowStartScreen = false;
            CrashLog.Write("LoadSpec: start screen hidden.");

            stage = "stopping playback";
            StopPlaybackSilently();
            CrashLog.Write("LoadSpec: playback stopped.");

            stage = "clearing selected layer";
            SelectedLayer = null;
            CrashLog.Write("LoadSpec: selected layer cleared.");

            stage = "resetting solo";
            ResetSolo();
            CrashLog.Write("LoadSpec: solo reset.");

            stage = "clearing deleted layers";
            ClearDeleted();
            CrashLog.Write("LoadSpec: deleted layers cleared.");

            stage = "ensuring duration option";
            EnsureLengthOption(spec.DurationSeconds);
            CrashLog.Write("LoadSpec: duration option ensured.");

            _loading = true;
            try
            {
                stage = "Project.Load (including Project.Changed event handlers)";
                CrashLog.Write("LoadSpec: calling Project.Load.");
                using (PerformanceLog.Measure("Project.ProjectModelLoad", $"layers={spec.Layers.Count()}"))
                    Project.Load(spec);
                CrashLog.Write("LoadSpec: Project.Load returned.");
            }
            finally
            {
                _loading = false;
            }

            stage = "resetting playhead";
            PlayheadSeconds = 0;
            CurrentFilePath = path;

            stage = "taking saved snapshot";
            using (PerformanceLog.Measure("Project.TakeSavedSnapshot"))
                _savedSnapshot = TakeSnapshot();
            IsDirty = false;

            if (path is not null)
            {
                stage = "updating recent project settings";
                Settings.LastProjectPath = path;
                Settings.AddRecentProject(path);
            }

            stage = "raising TimeText property change";
            OnPropertyChanged(nameof(TimeText));
            CrashLog.Write("LoadSpec: completed successfully.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteException($"EXCEPTION IN LoadSpec at stage '{stage}'", ex);
            throw;
        }
    }
}

/// <summary>A tile of the start screen.</summary>
public sealed record RecentProjectTile(string Path, string Name, string Folder, string DateText, string AgeText);
