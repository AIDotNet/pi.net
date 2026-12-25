namespace Pi.Tui;

/// <summary>
/// Generic undo stack with clone-on-push semantics (port of <c>undo-stack.ts</c>).
///
/// TS uses <c>structuredClone</c>; .NET has no universal deep-clone, so the caller supplies a clone
/// function. Pass <c>x =&gt; x</c> for immutable states.
///
/// Holds at most <see cref="UndoStackLimit"/> snapshots (upstream #13059); pushing more drops the oldest.
/// </summary>
public sealed class UndoStack<T>
{
    /// <summary>Most undo steps kept: bounds memory on long editing sessions. Port of <c>UNDO_STACK_LIMIT</c>.</summary>
    public const int UndoStackLimit = 1000;

    private readonly LinkedList<T> _stack = new();
    private readonly Func<T, T> _clone;

    public UndoStack(Func<T, T> clone) => _clone = clone;

    /// <summary>Push a deep clone of the given state onto the stack, dropping the oldest snapshot when full.</summary>
    public void Push(T state)
    {
        if (_stack.Count >= UndoStackLimit)
        {
            _stack.RemoveFirst();
        }

        _stack.AddLast(_clone(state));
    }

    /// <summary>Pop and return the most recent snapshot, or default if empty.</summary>
    public T? Pop()
    {
        if (_stack.Last is not { } last)
        {
            return default;
        }

        var value = last.Value;
        _stack.RemoveLast();
        return value;
    }

    /// <summary>Remove all snapshots.</summary>
    public void Clear() => _stack.Clear();

    public int Length => _stack.Count;
}
