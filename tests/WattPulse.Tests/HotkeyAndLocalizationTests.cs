using System.Windows.Input;
using WattPulse.Services;
using Xunit;

namespace WattPulse.Tests;

public sealed class HotkeyAndLocalizationTests
{
    [Theory]
    [InlineData("Alt+W", "Alt+W", "Alt + W", true)]
    [InlineData("ctrl+shift+p", "Ctrl+Shift+P", "Ctrl + Shift + P", true)]
    [InlineData("Control + Alt + F9", "Ctrl+Alt+F9", "Ctrl + Alt + F9", true)]
    [InlineData("F10", "F10", "F10", true)]
    [InlineData("None", "None", "—", false)]
    public void HotkeyParser_ParsesValidShortcutsAndFormatsCleanly(
        string input,
        string expectedConfig,
        string expectedDisplay,
        bool expectedEnabled)
    {
        Assert.True(HotkeyParser.TryParse(input, out var binding));
        Assert.Equal(expectedEnabled, binding.IsEnabled);
        Assert.Equal(expectedConfig, binding.ConfigString);
        Assert.Equal(expectedDisplay, binding.DisplayText);
    }

    [Theory]
    [InlineData("W")]          // Bare letter without modifier is rejected
    [InlineData("Alt")]        // Modifier-only is rejected
    [InlineData("Ctrl+InvalidKey")]
    public void HotkeyParser_RejectsUnsafeOrInvalidShortcuts(string input)
    {
        Assert.False(HotkeyParser.TryParse(input, out _));
        Assert.Equal("Alt+W", HotkeyParser.NormalizeConfigString(input));
    }

    [Fact]
    public void HotkeyParser_TryCreate_WorksFromWpfKeyAndModifiers()
    {
        Assert.True(HotkeyParser.TryCreate(ModifierKeys.Control | ModifierKeys.Shift, Key.W, out var binding));
        Assert.Equal("Ctrl+Shift+W", binding.ConfigString);
        Assert.Equal("Ctrl + Shift + W", binding.DisplayText);
        Assert.True((binding.Win32Modifiers & HotkeyParser.MOD_CONTROL) != 0);
        Assert.True((binding.Win32Modifiers & HotkeyParser.MOD_SHIFT) != 0);
    }

    [Fact]
    public void LocalizationService_SwitchesBetweenUkrainianAndEnglish()
    {
        var original = LocalizationService.CurrentLanguage;
        try
        {
            LocalizationService.CurrentLanguage = "uk";
            Assert.Equal("Вхід (AC/PD):", LocalizationService.T("HudInputPd"));

            LocalizationService.CurrentLanguage = "en";
            Assert.Equal("Input (AC/PD):", LocalizationService.T("HudInputPd"));
            Assert.Equal("~2h 15m", PowerCalculator.FormatTimeRemaining(TimeSpan.FromMinutes(135), "en"));
        }
        finally
        {
            LocalizationService.CurrentLanguage = original;
        }
    }
}
