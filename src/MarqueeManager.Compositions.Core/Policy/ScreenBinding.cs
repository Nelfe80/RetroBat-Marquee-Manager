namespace MarqueeManager.Compositions.Core.Policy;

/// <summary>Keep configuration indices stable for the current ES session.
/// An absent display never transfers its surfaces to the new occupant of its slot.</summary>
public sealed class ScreenBinding
{
    private readonly Dictionary<int, string> _devices = new();

    public void Observe(IReadOnlyList<string> devices)
    {
        for (int i = 0; i < devices.Count; i++)
            if (!_devices.ContainsKey(i) && !string.IsNullOrWhiteSpace(devices[i])
                && !_devices.Values.Contains(devices[i], StringComparer.OrdinalIgnoreCase))
                _devices.Add(i, devices[i]);
    }

    public string? Name(int configured) => _devices.GetValueOrDefault(configured);

    public static int Resolve(int configured, string? device, IReadOnlyList<string> current)
    {
        if (configured < 0) return -1;
        if (string.IsNullOrEmpty(device)) return configured < current.Count ? configured : -1;
        for (int i = 0; i < current.Count; i++)
            if (string.Equals(device, current[i], StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
