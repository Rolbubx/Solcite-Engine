using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SolciteEngine.Editor;

// Auto-save: every few minutes with unsaved work, once the hands are off, and before Play. It writes what Save writes
// (the open files, then the scenes) without compiling the scripts first, so a script with an error does not stop it.
// Off while playing, while a game is building and in a collaboration session.
public sealed partial class MapEditor
{
    private readonly AutoSaveClock _autoSave = new();
    private int _codeVersions;

    private bool HasUnsavedFiles => _documents.Any(d => d.Buffer.IsModified && !d.ChangedOnDisk);

    private void TickAutoSave(float deltaTime)
    {
        var mouse = _window.MouseState;
        int versions = _documents.Sum(d => d.Buffer.Version);
        bool busy = mouse.IsButtonDown(MouseButton.Left) || mouse.IsButtonDown(MouseButton.Right) || _gizmo.IsDragging || _stroking ||
                    versions != _codeVersions || (!CodeMode && G.WantTextInput);
        _codeVersions = versions;
        if (_autoSave.Tick(deltaTime, busy, HasUnsavedFiles, Settings.AutoSaveMinutes) && CanAutoSave()) AutoSave();
    }

    private bool CanAutoSave() =>
        Settings.AutoSave && Paths != null && !Playing && _net == null && !_builder.IsRunning && _window.LoadProblem == null &&
        // a project in the older format is converted by a Save of the user's own, not behind their back
        !(File.Exists(Paths.GeneratedGameFile) && !File.Exists(Paths.SceneList));

    /// <summary>
    /// Saves the scenes before changed C code is loaded, when they have unsaved edits: that code can close the editor.
    /// </summary>
    private void SaveScenesBeforeC()
    {
        CommitHistory();
        if (_autoSave.Edited && Scripts.Files.Any(ScriptWorkspace.IsC) && CanAutoSave() && !WriteGame(automatic: true)) _autoSave.Failed();
    }

    private void AutoSave()
    {
        bool ok = true;
        foreach (var document in _documents.Where(d => d.Buffer.IsModified && !d.ChangedOnDisk)) ok &= SaveDocument(document);
        if (ok && WriteGame(automatic: true)) return;
        _autoSave.Failed();
    }
}

/// <summary>When the next auto-save is due.</summary>
internal sealed class AutoSaveClock
{
    /// <summary>How long nothing must be happening before saving, in seconds.</summary>
    public const float Quiet = 3f;

    private float _sinceSave, _quiet;

    /// <summary>Something in the project was edited since the last Save.</summary>
    public bool Edited { get; private set; }

    public void MarkEdited() => Edited = true;

    public void Saved()
    {
        Edited = false;
        _sinceSave = 0f;
    }

    /// <summary>A save that did not work is tried again after another whole interval.</summary>
    public void Failed() => _sinceSave = 0f;

    /// <summary>True when it is time to save.</summary>
    public bool Tick(float seconds, bool busy, bool unsavedFiles, int minutes)
    {
        _sinceSave += seconds;
        _quiet = busy ? 0f : _quiet + seconds;
        return (Edited || unsavedFiles) && _quiet >= Quiet && _sinceSave >= Math.Max(1, minutes) * 60f;
    }
}
