namespace WattPulse.Services;

/// <summary>Reserve the new chord before releasing the old registration.</summary>
internal sealed class HotkeyRegistration(Func<int, HotkeyBinding, bool> register, Action<int> unregister)
{
    private const int First = 0x5750;
    public int Id { get; private set; } = First;
    public HotkeyBinding Binding { get; private set; } = HotkeyBinding.Disabled;

    public bool TrySet(HotkeyBinding binding)
    {
        if (binding == Binding) return true;
        var next = Id == First ? First + 1 : First;
        if (binding.IsEnabled && !register(next, binding)) return false;
        if (Binding.IsEnabled) unregister(Id);
        Binding = binding;
        Id = next;
        return true;
    }
}
