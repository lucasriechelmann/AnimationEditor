using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Commands;

public interface IEditorCommand
{
    string Description { get; }
    void Undo();
    void Redo();
}

/// <summary>
/// Snapshot-based clip edit command ensuring compound drags (retiming keys, curve handles, gizmo poses)
/// collapse into a single atomic, desync-free Undo/Redo entry.
/// </summary>
public sealed class ClipSnapshotCommand : IEditorCommand
{
    private readonly AnimationClip _target;
    private readonly AnimationClip _before;
    private readonly AnimationClip _after;

    public string Description { get; }

    public ClipSnapshotCommand(string description, AnimationClip target, AnimationClip beforeSnapshot, AnimationClip afterSnapshot)
    {
        Description = description;
        _target = target;
        _before = beforeSnapshot;
        _after = afterSnapshot;
    }

    public void Undo() => _target.RestoreFrom(_before);
    public void Redo() => _target.RestoreFrom(_after);
}

/// <summary>
/// Manages Undo/Redo stacks with drag-transaction batching.
/// </summary>
public sealed class CommandHistory
{
    private const int MaxHistoryDepth = 100;
    private readonly Stack<IEditorCommand> _undo = new();
    private readonly Stack<IEditorCommand> _redo = new();

    private AnimationClip? _pendingTarget;
    private AnimationClip? _pendingBefore;
    private string _pendingDesc = string.Empty;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? NextUndoDescription => _undo.Count > 0 ? _undo.Peek().Description : null;
    public string? NextRedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;
    public bool HasOpenTransaction => _pendingTarget != null;

    public void BeginClipTransaction(AnimationClip clip, string description)
    {
        if (_pendingTarget != null) return;
        _pendingTarget = clip;
        _pendingBefore = clip.Clone();
        _pendingDesc = description;
    }

    public void CommitClipTransaction()
    {
        if (_pendingTarget == null || _pendingBefore == null) return;
        var cmd = new ClipSnapshotCommand(_pendingDesc, _pendingTarget, _pendingBefore, _pendingTarget.Clone());
        _pendingTarget = null;
        _pendingBefore = null;
        Push(cmd);
    }

    public void CancelClipTransaction()
    {
        if (_pendingTarget != null && _pendingBefore != null)
            _pendingTarget.RestoreFrom(_pendingBefore);
        _pendingTarget = null;
        _pendingBefore = null;
    }

    public void RecordClipEdit(AnimationClip clip, string description, Action editAction)
    {
        var before = clip.Clone();
        editAction();
        var after = clip.Clone();
        Push(new ClipSnapshotCommand(description, clip, before, after));
    }

    public void Push(IEditorCommand command)
    {
        _undo.Push(command);
        _redo.Clear();

        if (_undo.Count > MaxHistoryDepth)
        {
            var items = _undo.ToArray();
            _undo.Clear();
            for (int i = MaxHistoryDepth - 1; i >= 0; i--)
                _undo.Push(items[i]);
        }
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var cmd = _undo.Pop();
        cmd.Undo();
        _redo.Push(cmd);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var cmd = _redo.Pop();
        cmd.Redo();
        _undo.Push(cmd);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _pendingTarget = null;
        _pendingBefore = null;
    }
}
