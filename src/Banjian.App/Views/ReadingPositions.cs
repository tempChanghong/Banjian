using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Banjian.Views;

// Retain positions only within this reading context. A later selection wins over
// any restore waiting for the preceding document's layout pass.
internal sealed class ReadingPositions
{
    private readonly Dictionary<string, double> _offsets = new(StringComparer.Ordinal);
    private string? _current;
    private int _generation;
    private bool _restoring;

    internal void Clear()
    {
        _offsets.Clear();
        _current = null;
        _restoring = false;
        ++_generation;
    }

    internal void Retain(IEnumerable<string> remaining)
    {
        var ids = remaining.ToHashSet(StringComparer.Ordinal);
        foreach (string key in _offsets.Keys.Where(key => !ids.Contains(key)).ToArray()) _offsets.Remove(key);
        if (_current is not null && !ids.Contains(_current))
        {
            _current = null;
            ++_generation;
        }
    }

    internal void Switch(ScrollViewer reader, string? key)
    {
        if (_current == key) return;
        if (_current is not null && !_restoring) _offsets[_current] = reader.Offset.Y;
        _current = key;
        int generation = ++_generation;
        _restoring = false;
        if (key is null) return;
        reader.Offset = Vector.Zero;
        if (!_offsets.TryGetValue(key, out double y) || y <= 0) return;
        _restoring = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _generation) return;
            _restoring = false;
            reader.Offset = new Vector(0, Math.Clamp(y, 0, Math.Max(0, reader.Extent.Height - reader.Viewport.Height)));
        }, DispatcherPriority.Loaded);
    }
}
