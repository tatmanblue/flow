namespace Flow.Model;

/// <summary>Snapshot-based undo/redo. Each entry is a serialized diagram.</summary>
public sealed class UndoStack
{
    private const int MAX_ENTRIES = 200;
    private readonly List<string> undo = [];
    private readonly Stack<string> redo = new();

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public void Push(string snapshot)
    {
        if (undo.Count > 0 && undo[^1] == snapshot) return;
        undo.Add(snapshot);
        if (undo.Count > MAX_ENTRIES) undo.RemoveAt(0);
        redo.Clear();
    }

    public string? Undo(string current)
    {
        if (undo.Count == 0) return null;
        string s = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        redo.Push(current);
        return s;
    }

    public string? Redo(string current)
    {
        if (redo.Count == 0) return null;
        undo.Add(current);
        return redo.Pop();
    }

    public void Clear()
    {
        undo.Clear();
        redo.Clear();
    }
}
