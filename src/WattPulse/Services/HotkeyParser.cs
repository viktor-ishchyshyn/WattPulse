using System.Windows.Input;

namespace WattPulse.Services;

public readonly record struct HotkeyBinding(
    uint Win32Modifiers,
    uint VirtualKey,
    ModifierKeys Modifiers,
    Key Key,
    string ConfigString,
    string DisplayText)
{
    public bool IsEnabled => VirtualKey != 0;

    public static HotkeyBinding Disabled => new(0, 0, ModifierKeys.None, Key.None, "None", "—");
}

public static class HotkeyParser
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public static string NormalizeConfigString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Alt+W";
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Off", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        return TryParse(trimmed, out var binding) ? binding.ConfigString : "Alt+W";
    }

    public static bool TryParse(string? raw, out HotkeyBinding binding)
    {
        binding = HotkeyBinding.Disabled;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            binding = HotkeyBinding.Disabled;
            return true;
        }

        var parts = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var mods = ModifierKeys.None;
        Key key = Key.None;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    mods |= ModifierKeys.Control;
                    break;
                case "alt":
                    mods |= ModifierKeys.Alt;
                    break;
                case "shift":
                    mods |= ModifierKeys.Shift;
                    break;
                case "win":
                case "windows":
                    mods |= ModifierKeys.Windows;
                    break;
                default:
                    if (key != Key.None || !TryParseKeyToken(part, out key))
                    {
                        return false;
                    }
                    break;
            }
        }

        return TryCreate(mods, key, out binding);
    }

    public static bool TryCreate(ModifierKeys modifiers, Key key, out HotkeyBinding binding)
    {
        binding = HotkeyBinding.Disabled;

        if (key == Key.None || IsModifierOnlyKey(key))
        {
            return false;
        }

        var isFunctionKey = key is >= Key.F1 and <= Key.F12;
        if (modifiers == ModifierKeys.None && !isFunctionKey)
        {
            // Require at least one modifier for regular keys so global typing is never hijacked.
            return false;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0)
        {
            return false;
        }

        uint winMods = MOD_NOREPEAT;
        if (modifiers.HasFlag(ModifierKeys.Control)) winMods |= MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Alt)) winMods |= MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Shift)) winMods |= MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) winMods |= MOD_WIN;

        var tokens = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) tokens.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) tokens.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) tokens.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) tokens.Add("Win");
        tokens.Add(FormatKeyToken(key));

        var configString = string.Join("+", tokens);
        var displayText = string.Join(" + ", tokens);

        binding = new HotkeyBinding(winMods, vk, modifiers, key, configString, displayText);
        return true;
    }

    public static bool IsModifierOnlyKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System or Key.DeadCharProcessed;

    private static bool TryParseKeyToken(string token, out Key key)
    {
        key = Key.None;

        if (token.Length == 1 && token[0] is >= '0' and <= '9')
        {
            key = Key.D0 + (token[0] - '0');
            return true;
        }

        if (token.Equals("`", StringComparison.Ordinal) || token.Equals("Tilde", StringComparison.OrdinalIgnoreCase))
        {
            key = Key.Oem3;
            return true;
        }

        return Enum.TryParse(token, ignoreCase: true, out key) && !IsModifierOnlyKey(key);
    }

    private static string FormatKeyToken(Key key)
    {
        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        return key == Key.Oem3 ? "`" : key.ToString();
    }
}
