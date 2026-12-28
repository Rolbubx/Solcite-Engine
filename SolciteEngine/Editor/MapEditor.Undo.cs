using SolciteEngine.Core;
using SolciteEngine.Editor.Undo;

namespace SolciteEngine.Editor;

// Undo / Redo (Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z, and the toolbar). Each scene has its own history and the game UI has one
// (used while the UI tab is in front). A step is recorded once an action is over: the mouse released, no text being typed.
// Not available while playing or in a collaboration session; creating, deleting and renaming scenes are not recorded.
public sealed partial class MapEditor
{
    private readonly Dictionary<Scene, UndoHistory> _sceneHistory = new();
    private UndoHistory? _uiHistory;
    private bool _historyDirty;
    private int _idleFrames;

    private bool UndoAvailable => !Playing && _net == null;

    private UndoHistory SceneHistory
    {
        get
        {
            var scene = Scene;
            if (!_sceneHistory.TryGetValue(scene, out var history))
                _sceneHistory[scene] = history = new UndoHistory(() => SceneCapture.Scene(scene, _window.Renderer.Post, ScriptTypeByName));
            return history;
        }
    }

    private UndoHistory UiHistory => _uiHistory ??= new UndoHistory(() => SceneCapture.Ui(_window.GameUi));

    private UndoHistory ActiveHistory => UiMode ? UiHistory : SceneHistory;

    private Type? ScriptTypeByName(string fullName) =>
        Scripts.AllTypes.Append(typeof(Scripting.MissingScript)).FirstOrDefault(t => t.FullName == fullName);

    /// <summary>Something may have been edited: record it once the action is over.</summary>
    private void MarkEdited() => _historyDirty = true;

    private void TickHistory()
    {
        if (!UndoAvailable) return;
        _ = SceneHistory;   // the starting point, taken before anything is edited
        _ = UiHistory;

        var mouse = _window.MouseState;
        bool busy = mouse.IsButtonDown(MouseButton.Left) || G.WantTextInput || _gizmo.IsDragging || _stroking;
        if (busy)
        {
            _historyDirty = true;
            _idleFrames = 0;
        }
        // One frame more: the interface applies a click when it draws, after this
        else if (_historyDirty && ++_idleFrames >= 2) CommitHistory();
    }

    private void CommitHistory()
    {
        _historyDirty = false;
        _idleFrames = 0;
        if (!UndoAvailable) return;
        if (SceneHistory.Commit() | UiHistory.Commit()) _autoSave.MarkEdited();
    }

    /// <summary>The present becomes the starting point of the next step (nothing to undo between the two).</summary>
    private void RebaseHistory()
    {
        _historyDirty = false;
        if (!UndoAvailable) return;
        SceneHistory.Rebase();
        UiHistory.Rebase();
    }

    private void ClearHistory()
    {
        foreach (var history in _sceneHistory.Values) history.Clear();
        _uiHistory?.Clear();
    }

    public void Undo() => Step(redo: false);

    public void Redo() => Step(redo: true);

    private void Step(bool redo)
    {
        if (!UndoAvailable)
        {
            Say(Playing ? "Stop playing to undo or redo." : "Undo and redo are off during a collaboration session.", error: true);
            return;
        }
        if (_gizmo.IsDragging || _stroking) return;
        CommitHistory();
        var history = ActiveHistory;
        if (!(redo ? history.Redo() : history.Undo()))
        {
            Say(redo ? "Nothing to redo." : "Nothing to undo.");
            return;
        }
        _autoSave.MarkEdited();
        DropStaleSelection();
        Say(redo ? "Redone." : "Undone.");
    }

    // What was selected may have left the scene
    private void DropStaleSelection()
    {
        if (Selected is { } obj && (obj.IsDestroyed || obj.Scene != Scene)) Selected = null;
        if (SelectedLight is PointLight point && !Scene.PointLights.Contains(point)) SelectLight(null);
        if (SelectedLight is SpotLight spot && !Scene.SpotLights.Contains(spot)) SelectLight(null);
        if (SelectedLight is ReflectionProbe probe && !Scene.ReflectionProbes.Contains(probe)) SelectLight(null);
        if (SelectedLight is IrradianceVolume volume && !Scene.IrradianceVolumes.Contains(volume)) SelectLight(null);
        if (SelectedWater != null && !Scene.Waters.Contains(SelectedWater)) SelectWater(null);
        if (SelectedFluid != null && !Scene.Fluids.Contains(SelectedFluid)) SelectFluid(null);
        if (SelectedSource != null && SelectedFluid?.Sources.Contains(SelectedSource) != true) SelectedSource = null;
        _fluidBox = null;
        if (SelectedSound != null && !Scene.Sounds.Contains(SelectedSound)) SelectedSound = null;
        if (GrassSelected && Scene.Grass == null) GrassSelected = false;
        if (SelectedUi != null && !_window.GameUi.Traverse().Contains(SelectedUi)) SelectUi(null);
    }

    /// <summary>
    /// Takes an object out of the scene for a delete. It is kept (not destroyed) so Undo can bring it back; what was
    /// attached to it stays where it is, on its own.
    /// </summary>
    private void DeleteFromScene(GameObject obj)
    {
        if (!UndoAvailable)
        {
            obj.Destroy();
            return;
        }
        foreach (var light in Scene.PointLights) if (light.Follow is { } f && obj.Contains(f)) light.AttachTo(null);
        foreach (var light in Scene.SpotLights) if (light.Follow is { } f && obj.Contains(f)) light.AttachTo(null);
        foreach (var sound in Scene.Sounds) if (sound.Follow is { } f && obj.Contains(f)) sound.AttachTo(null);
        if (obj.Parent != null) obj.Parent.RemoveChild(obj);
        else Scene.Remove(obj);
    }

    /// <summary>Disposes a deleted thing at once when there is no history to keep it for.</summary>
    private void DisposeDeleted(IDisposable deleted)
    {
        if (!UndoAvailable) deleted.Dispose();
    }
}
