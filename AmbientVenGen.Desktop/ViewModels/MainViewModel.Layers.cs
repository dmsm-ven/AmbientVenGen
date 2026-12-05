using AmbientVenGen.Desktop.Views;
using AmbientVenGen.Core.Audio;
using AmbientVenGen.Core.Diagnostics;
using AmbientVenGen.Core.Composition;
using AmbientVenGen.Core.Export;
using AmbientVenGen.Core.Projects;
using AmbientVenGen.Desktop.Services.Audio;
using AmbientVenGen.Desktop.Services;
using AmbientVenGen.Desktop.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace AmbientVenGen.Desktop.ViewModels;

/// <summary>Layers: add, delete, duplicate, undo, randomize, source and templates.</summary>
public partial class MainViewModel
{
    // ---------------------------------------------------------------- layers and templates

    private readonly LayerFileService _layerFiles = new();

    [RelayCommand]
    private void AddLayer()
    {
        // A big window with the layer types (and "open from file"): a click on a tile adds that layer.
        if (AddLayerWindow.Ask() is not { } choice)
            return;

        if (choice == AddLayerChoice.OpenFile)
        {
            OpenLayerFile();
            return;
        }

        NewLayer.Type = choice switch
        {
            AddLayerChoice.Pad => LayerType.Pad,
            AddLayerChoice.Noise => LayerType.Noise,
            AddLayerChoice.FieldRecord => LayerType.FieldRecord,
            _ => LayerType.Drone
        };

        double total = Project.DurationSeconds;
        int number = Project.Layers.Count(layer => layer.Type == NewLayer.Type) + 1;

        if (NewLayer.Type == LayerType.FieldRecord)
        {
            // A recording layer needs a file: choose it in the preset library ("Add new Layer" there adds the layer).
            _presetLibraryWindowService.Show();
            StatusMessage = "Choose a recording in the library and press \"Add new Layer\"";
            return;
        }

        Layer created = NewLayer.CreateLayer($"{NewLayer.Type} {number}");
        created.DurationSeconds = Math.Clamp(created.DurationSeconds, MinLayerSeconds, total);
        created.StartSeconds = Math.Clamp(created.StartSeconds, 0, Math.Max(0, total - created.DurationSeconds));

        Project.Layers.Add(created);
        SelectedLayer = created;
        StatusMessage = $"Added layer: {created.Name}";
    }

    /// <summary>Saves the selected layer (only this one) into a .aflay file.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void SaveSelectedLayer()
    {
        if (SelectedLayer is not { } layer)
            return;

        string? path = _fileDialogService.ChooseLayerSavePath(layer.Name);
        if (path is null)
            return;

        try
        {
            _layerFiles.Save(path, layer.ToSpec());
            StatusMessage = $"Layer saved: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _messageService.ShowError($"Cannot save the layer:\n{ex.Message}");
        }
    }

    // The layer of the file is copied into the project as a new layer; the file itself stays as it is.
    private void OpenLayerFile()
    {
        string? path = _fileDialogService.ChooseLayerToOpen();
        if (path is null)
            return;

        try
        {
            Layer created = Layer.FromSpec(_layerFiles.Load(path));
            double total = Project.DurationSeconds;

            created.DurationSeconds = Math.Clamp(created.DurationSeconds, MinLayerSeconds, total);
            created.StartSeconds = Math.Clamp(created.StartSeconds, 0, Math.Max(0, total - created.DurationSeconds));

            Project.Layers.Add(created);
            SelectedLayer = created;
            StatusMessage = $"Added layer from file: {created.Name}";
        }
        catch (Exception ex)
        {
            _messageService.ShowError($"Cannot open the layer:\n{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void DeleteSelectedLayer()
    {
        Layer? layer = SelectedLayer;
        if (layer is null)
            return;

        // The single-layer playback ends with its layer (the other layers get their Mute state back first).
        if (IsSoloActive)
            IsSoloActive = false;

        int index = Project.Layers.IndexOf(layer);

        SelectedLayer = null;
        Project.Layers.Remove(layer);

        _deletedLayers.Push(new DeletedLayer(layer, index));
        UndoDeleteCommand.NotifyCanExecuteChanged();
        StatusMessage = $"Removed layer: {layer.Name}";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void DuplicateSelectedLayer()
    {
        if (SelectedLayer is not { } source)
            return;

        Layer copy = Layer.FromSpec(source.ToSpec());
        copy.Name = $"{source.Name} copy";
        copy.Seed = Random.Shared.Next(1, int.MaxValue);

        int index = Project.Layers.IndexOf(source);
        Project.Layers.Insert(index < 0 ? Project.Layers.Count : index + 1, copy);
        SelectedLayer = copy;
        StatusMessage = $"Duplicated layer: {copy.Name}";
    }

    private bool CanUndoDelete() => _deletedLayers.Count > 0;

    /// <summary>Brings back the layer removed last (repeat to go further back), at its old place.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoDelete))]
    private void UndoDelete()
    {
        if (!_deletedLayers.TryPop(out DeletedLayer? deleted))
            return;

        Project.Layers.Insert(Math.Clamp(deleted.Index, 0, Project.Layers.Count), deleted.Layer);
        SelectedLayer = deleted.Layer;
        UndoDeleteCommand.NotifyCanExecuteChanged();
        StatusMessage = $"Restored layer: {deleted.Layer.Name}";
    }

    /// <summary>Back to the sound settings of a newly created layer (name, mute, position, length, repeats and file stay).</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void ClearSelectedLayer()
    {
        if (SelectedLayer is not { } layer)
            return;

        LayerDefaults.Reset(layer);
        StatusMessage = $"Cleared layer: {layer.Name}";
    }

    /// <summary>New random sound settings for the selected layer (name, position, length and file stay).</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void RandomizeSelectedLayer()
    {
        if (SelectedLayer is not { } layer)
            return;

        LayerDefaults.Randomize(layer, Random.Shared);
        StatusMessage = $"Randomized layer: {layer.Name}";
    }

    /// <summary>Adds a recording (from the preset library) as a new Field record layer.</summary>
    private void AddFieldRecordLayer(string path, string name, double fileSeconds)
    {
        double total = Project.DurationSeconds;

        Layer layer = LayerDefaults.Create(LayerType.FieldRecord, name);
        layer.SourcePath = path;

        // The layer is as long as the recording itself (not longer than the project); the whole file is looped.
        double length = fileSeconds > 0 ? fileSeconds : 180;
        layer.LoopDuration = fileSeconds > 0 ? fileSeconds : 0;
        layer.DurationSeconds = Math.Clamp(length, MinLayerSeconds, total);
        layer.FadeInSeconds = layer.FadeOutSeconds = Math.Min(30, layer.DurationSeconds / 2);

        Project.Layers.Add(layer);
        SelectedLayer = layer;
        StatusMessage = $"Added layer: {layer.Name}";
    }

    /// <summary>The name of the selected layer when it is a Field record layer (the library can replace its file), else null.</summary>
    private string? FieldRecordTargetName => SelectedLayer is { Type: LayerType.FieldRecord } layer ? layer.Name : null;

    /// <summary>Puts another recording (from the preset library) into the selected Field record layer.</summary>
    private void ReplaceFieldRecordSource(string path, string name)
    {
        if (SelectedLayer is not { Type: LayerType.FieldRecord } layer)
        {
            StatusMessage = "Select a Field record layer first";
            return;
        }

        // A layer that carries the name of its old file (the default for a recording) follows the new file;
        // a name the user typed himself is kept.
        string? oldPath = layer.SourcePath;
        bool autoNamed = !string.IsNullOrEmpty(oldPath)
            && (string.Equals(layer.Name, Path.GetFileNameWithoutExtension(oldPath), StringComparison.OrdinalIgnoreCase)
                || string.Equals(layer.Name, Path.GetFileName(oldPath), StringComparison.OrdinalIgnoreCase));

        layer.SourcePath = path;
        layer.LoopStart = 0;
        layer.LoopDuration = 0; // the whole new file; the real length is filled in when it is known
        if (autoNamed)
            layer.Name = name;

        StatusMessage = $"{layer.Name}: {Path.GetFileName(path)}";
    }

    // ---- copy / paste of the format (the sound settings) of a layer

    private LayerSpec? _layerFormat;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasteLayerFormatCommand))]
    private bool _hasLayerFormat;

    /// <summary>Remembers all settings of a layer; "Paste format" in the menu of another layer applies them.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedLayer))]
    private void CopyLayerFormat()
    {
        if (SelectedLayer is not { } layer)
            return;

        _layerFormat = layer.ToSpec();
        HasLayerFormat = true;
        StatusMessage = $"Format of \"{layer.Name}\" copied: right-click another layer on the timeline - Paste format";
    }

    private bool CanPasteLayerFormat(Layer? layer) => _layerFormat is not null && layer is not null;

    [RelayCommand(CanExecute = nameof(CanPasteLayerFormat))]
    private void PasteLayerFormat(Layer? layer)
    {
        if (_layerFormat is null || layer is null)
            return;

        layer.ApplyFormat(_layerFormat);
        StatusMessage = $"Format pasted into \"{layer.Name}\"";
    }

    /// <summary>Lets the user pick another audio file for the selected Field record layer.</summary>
    [RelayCommand]
    private void ChangeSource()
    {
        if (SelectedLayer is not { Type: LayerType.FieldRecord } layer)
            return;

        _presetLibraryWindowService.Show();
        StatusMessage = "Choose a recording in the library and press \"Replace in current Layer\"";
    }

    // Layers of a replaced project cannot be restored into the new one.
    private void ClearDeleted()
    {
        _deletedLayers.Clear();
        UndoDeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>True while the stretched / transposed sound of the selected Field record layer is being calculated.</summary>
    [ObservableProperty]
    private bool _isSelectedSourceProcessing;

    /// <summary>Stretch / pitch results are being calculated: shown as a progress bar in the status bar.</summary>
    [ObservableProperty]
    private bool _isRebuilding;

    [ObservableProperty]
    private double _rebuildProgress;

    [ObservableProperty]
    private string _rebuildText = "";

    private System.Windows.Threading.DispatcherTimer? _rebuildTimer;

    private void UpdateRebuild()
    {
        (int jobs, double progress) = SampleLibrary.GetProcessing();
        IsRebuilding = jobs > 0;
        RebuildProgress = progress;
        RebuildText = jobs > 1 ? $"Processing recordings ({jobs})  {progress:P0}" : $"Processing recording  {progress:P0}";

        // The progress changes inside the calculation, so it is polled while there is work.
        if (jobs > 0 && _rebuildTimer is null)
        {
            _rebuildTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _rebuildTimer.Tick += (_, _) => UpdateRebuild();
            _rebuildTimer.Start();
        }
        else if (jobs == 0 && _rebuildTimer is not null)
        {
            _rebuildTimer.Stop();
            _rebuildTimer = null;
        }
    }

    private void RefreshProcessing()
    {
        OnPropertyChanged(nameof(SelectedLayerTimeText));
        UpdateRebuild();
        RefreshSelectedProcessing();
    }

    /// <summary>Length of the selected recording (for the trim sliders); at least 1 s.</summary>
    [ObservableProperty]
    private double _selectedSourceSeconds = 1;

    /// <summary>"Piece 1:32 of 5:00" for the selected recording.</summary>
    [ObservableProperty]
    private string _selectedPieceText = "";

    private void RefreshSelectedProcessing()
    {
        IsSelectedSourceProcessing = SelectedLayer is { Type: LayerType.FieldRecord, SourcePath: { Length: > 0 } path } layer
            && SampleLibrary.IsPending(path, layer.Transform);

        RefreshPiece();
    }

    private void RefreshPiece()
    {
        if (SelectedLayer is not { Type: LayerType.FieldRecord, SourcePath: { Length: > 0 } path } layer)
        {
            SelectedPieceText = "";
            return;
        }

        DecodedSample? sample = SampleLibrary.TryGet(path);

        if (sample is null)
        {
            SelectedPieceText = SampleLibrary.IsMissing(path) ? "File is missing" : "";

            // not decoded yet: ask again when it is (a missing file is not asked for again: it would never end)
            if (!SampleLibrary.IsMissing(path))
            {
                SampleLibrary.Request(path, SampleTransform.None).ContinueWith(
                    task => { if (task.Result is not null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(RefreshPiece)); },
                    TaskScheduler.Default);
            }

            return;
        }

        double total = sample.Frames / (double)ProjectMixer.SampleRate;
        SelectedSourceSeconds = Math.Max(1, total);

        // "0" means "up to the end of the file": show (and keep) the real length, without making the project "changed".
        if (layer.LoopDuration <= 0)
        {
            bool wasDirty = IsDirty;
            layer.LoopDuration = Math.Round(Math.Max(SampleTransform.MinPieceSeconds, total - layer.LoopStart), 3);

            if (!wasDirty)
            {
                _savedSnapshot = TakeSnapshot();
                IsDirty = false;
            }
        }

        (int begin, int end) = SampleTransform.PieceOf(sample.Frames, layer.LoopStart, layer.LoopDuration, ProjectMixer.SampleRate);
        double piece = (end - begin) / (double)ProjectMixer.SampleRate;
        SelectedPieceText = $"Loop {FormatClock(begin / (double)ProjectMixer.SampleRate)} - {FormatClock(end / (double)ProjectMixer.SampleRate)} of {FormatClock(total)}"
            + $"  ·  one loop plays {FormatLength(layer.LoopPassOf(piece))}";
    }

    private static string FormatLength(double seconds) =>
        seconds < 60 ? FormattableString.Invariant($"{seconds:0.0} s") : FormatClock(seconds);

    private static string FormatClock(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Round(seconds));
        return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss");
    }

    private void OnProjectChanged()
    {
        using var timing = PerformanceLog.Measure("Project.OnProjectChanged", $"layers={Project.Layers.Count} loading={_loading}");
        string stage = "entered OnProjectChanged";
        CrashLog.Write("OnProjectChanged: entered.");

        try
        {
            stage = "updating interval panel";
            using (PerformanceLog.Measure("Project.RefreshIntervalPanel"))
            {
                if (IntervalLayersOutdated())
                    BuildIntervalPanel();
                else
                    RefreshCurrentInterval();
            }

            stage = "requesting source sample decoding";
            using (PerformanceLog.Measure("Project.RequestAudioSources"))
            {
                foreach (Layer layer in Project.Layers)
                {
                    if (layer.Type == LayerType.FieldRecord && !layer.Muted && !string.IsNullOrEmpty(layer.SourcePath))
                    {
                        SampleLibrary.Request(layer.SourcePath, layer.Transform);

                        // the repeats may be processed in their own way: start those too
                        foreach (SampleTransform extra in layer.ToSpec().AllTransforms().Skip(1))
                            SampleLibrary.Request(layer.SourcePath, extra);
                    }
                }
            }

            stage = "refreshing processing state";
            using (PerformanceLog.Measure("Project.RefreshProcessingState"))
                RefreshProcessing();

            // Spectrograms: only layers whose sound changed are analysed again, 1.5 s after the last change.
            stage = "updating spectrograms";
            if (ShowSpectrogram)
            {
                using (PerformanceLog.Measure("Project.ScheduleSpectrograms", $"layers={Project.Layers.Count}"))
                    Spectrograms.Update(Project.Layers, Project.Seed);
            }

            stage = "refreshing dirty state";
            if (!_loading)
            {
                using (PerformanceLog.Measure("Project.RefreshDirtySnapshot"))
                    RefreshDirty();
            }

            stage = "clamping playhead";
            if (PlayheadSeconds > Project.DurationSeconds)
                PlayheadSeconds = Project.DurationSeconds;

            stage = "notifying TimeText";
            OnPropertyChanged(nameof(TimeText));

            stage = "updating playback";
            if (IsPlaying)
            {
                using (PerformanceLog.Measure("Playback.UpdateProjectSpec"))
                    _playbackService.Update(Project.ToSpec());
            }

            CrashLog.Write("OnProjectChanged: completed.");
        }
        catch (Exception ex)
        {
            CrashLog.WriteException($"EXCEPTION IN OnProjectChanged at stage '{stage}'", ex);
            throw;
        }
    }

    // Makes sure the "Length" ComboBox has an entry for the given length (e.g. from a loaded file).
    private void EnsureLengthOption(double seconds)
    {
        if (LengthOptions.Any(option => Math.Abs(option.Value - seconds) < 1e-6))
            return;

        int index = 0;
        while (index < LengthOptions.Count && LengthOptions[index].Value < seconds)
            index++;

        LengthOptions.Insert(index, new Choice<double>($"{seconds / 60.0:0.#} min", seconds));
    }
}
