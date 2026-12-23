using SolciteEngine.Core;

namespace SolciteEngine.Editor.Undo;

/// <summary>
/// Undo and redo over <see cref="EditState"/>s. It does not watch each edit: <see cref="Commit"/> is called once an
/// action is over (a drag, a click, a brush stroke), and what changed since the previous call becomes one step.
/// </summary>
public sealed class UndoHistory
{
    public const int MaxSteps = 100;

    private readonly Func<EditState> _capture;
    private readonly LinkedList<EditState> _undo = new();
    private readonly Stack<EditState> _redo = new();
    private EditState _current;

    public UndoHistory(Func<EditState> capture)
    {
        _capture = capture;
        _current = capture();
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Records what changed since the last call as one step. False if nothing did.</summary>
    public bool Commit()
    {
        var now = _capture();
        if (now.SameAs(_current)) return false;
        now.ShareWith(_current);
        var dropped = new List<EditState>(_redo);
        _redo.Clear();
        _undo.AddLast(_current);
        _current = now;
        if (_undo.Count > MaxSteps)
        {
            dropped.Add(_undo.First!.Value);
            _undo.RemoveFirst();
        }
        Release(dropped);
        return true;
    }

    /// <summary>Takes the present state as it is, without making a step of it (after Stop, or a script reload).</summary>
    public void Rebase() => _current = _capture();

    public bool Undo()
    {
        Commit();
        if (_undo.Last is not { } step) return false;
        _redo.Push(_current);
        _undo.RemoveLast();
        Restore(step.Value);
        return true;
    }

    public bool Redo()
    {
        Commit();   // a new edit since the undo forgets the steps to redo
        if (!_redo.TryPop(out var step)) return false;
        _undo.AddLast(_current);
        Restore(step);
        return true;
    }

    /// <summary>Forgets every step, releasing the deleted things kept for them.</summary>
    public void Clear()
    {
        _current = _capture();
        var dropped = _undo.Concat(_redo).ToList();
        _undo.Clear();
        _redo.Clear();
        Release(dropped);
    }

    private void Restore(EditState state)
    {
        state.RestoreFrom(_capture());
        _current = _capture();
    }

    // Deleted objects stay alive while a step can bring them back; after that they are destroyed
    private void Release(List<EditState> dropped)
    {
        if (dropped.Count == 0) return;
        var needed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var state in _undo.Concat(_redo).Append(_current)) needed.UnionWith(state.Resources);
        foreach (var resource in dropped.SelectMany(s => s.Resources).Distinct(ReferenceEqualityComparer.Instance))
        {
            if (needed.Contains(resource!)) continue;
            if (resource is GameObject obj) obj.Destroy();
            else (resource as IDisposable)?.Dispose();
        }
    }
}
