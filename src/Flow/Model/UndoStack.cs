namespace Flow.Model;

/// <summary>Snapshot-based undo/redo. Each entry is a serialized diagram.</summary>
public sealed class UndoStack
{
    private const int MaxEntries = 200;
    private readonly List<string> _undo = [];
    private readonly Stack<string> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Push(string snapshot)
    {
        if (_undo.Count > 0 && _undo[^1] == snapshot) return;
        _undo.Add(snapshot);
        if (_undo.Count > MaxEntries) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public string? Undo(string current)
    {
        if (_undo.Count == 0) return null;
        var s = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(current);
        return s;
    }

    public string? Redo(string current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(current);
        return _redo.Pop();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
