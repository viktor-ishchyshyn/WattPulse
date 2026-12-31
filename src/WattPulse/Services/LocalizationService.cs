namespace WattPulse.Services;

public static class LocalizationService
{
    private static string _language = "uk";

    public static string CurrentLanguage
    {
        get => _language;
        set
        {
            var normalized = string.Equals(value, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "uk";
            if (_language == normalized)
            {
                return;
            }

            _language = normalized;
            LanguageChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public static event EventHandler? LanguageChanged;

    public static string T(string key, string? language = null)
    {
        var table = (language ?? _language) == "en" ? En : Uk;
        if (table.TryGetValue(key, out var text))
        {
            return text;
        }

        return Uk.TryGetValue(key, out var fallback) ? fallback : key;
    }

    private static readonly Dictionary<string, string> Uk = new(StringComparer.Ordinal)
    {
        // App & Single Instance
        ["AlreadyRunning"] = "WattPulse вже запущено. Перевірте іконку в системному треї або натисніть {0}.",
        ["HotkeyConflictBalloonTitle"] = "WattPulse — Конфлікт гарячої клавіші",
        ["HotkeyConflictBalloonBody"] = "Комбінація {0} зайнята іншою програмою. Ви можете змінити її у «Налаштуваннях».",
        ["PawnIoBalloonTitle"] = "WattPulse — потрібний PawnIO для CPU",
        ["PawnIoBalloonBody"] = "Для зчитування CPU Package Power встановіть підписаний драйвер PawnIO (pawnio.eu). GPU та батарея працюють одразу.",
        ["DischargeAlertBalloonTitle"] = "WattPulse — Батарея розряджається на живленні",
        ["DischargeAlertBalloonBody"] = "Батарея продовжує розряджатися із підключеним живленням.",
        ["AutostartTitle"] = "WattPulse — Автозапуск",

        // Overlay HUD
        ["HudInputPd"] = "Вхід (AC/PD):",
        ["HudSystem"] = "Система:",
        ["HudBattery"] = "Батарея:",
        ["HudBatteryOnly"] = "0 W (АКБ)",
        ["HudBreakdownBatterySource"] = "за АКБ",
        ["HudAlertWithEta"] = "Розряд • {0}",
        ["HudAlertNoEta"] = "Розряд на живленні",
        ["PowerUnknown"] = "Джерело живлення невідоме",
        ["NoCpu"] = "Немає даних CPU • перевірте PawnIO",
        ["NoGpu"] = "Немає даних GPU",
        ["NoBatteryRate"] = "Потужність батареї невідома",
        ["UncertainInput"] = "Неузгоджені показники живлення",
        ["Remaining"] = "Залишилось",
        ["CalibWait"] = "Для калібрування потрібно 15–20 с стабільного навантаження та дані всіх датчиків.",
        ["SaveError"] = "Не вдалося зберегти налаштування",
        ["ConfigRecovered"] = "Налаштування пошкоджено. Копію збережено поруч із config.json.",
        ["PowerError"] = "Помилка моніторингу. Подробиці в журналі WattPulse.",
        ["HudDragHintAlt"] = "Перетягніть оверлей",
        ["HudDragHintManual"] = "Перетягніть • ПКМ — зафіксувати",

        // Tray Tooltip & Flyout
        ["TrayTooltipDefault"] = "WattPulse — моніторинг живлення",
        ["TrayTooltipBatOnly"] = "АКБ",
        ["TrayTooltipSys"] = "Сис",
        ["TrayTooltipBat"] = "АКБ",
        ["TraySubtitleAc"] = "Живлення підключено (AC / PD)",
        ["TraySubtitleBat"] = "Робота від акумулятора",
        ["TrayCardPd"] = "Вхід AC/PD",
        ["TrayCardSystem"] = "Система",
        ["TrayCardBattery"] = "Батарея",
        ["TrayShowOverlay"] = "Показувати оверлей",
        ["TrayMoveOverlay"] = "Режим переміщення",
        ["TrayAutostart"] = "Автозапуск з Windows",
        ["TrayPdPresetLabel"] = "Ліміт PD",
        ["TrayLanguageLabel"] = "Мова",
        ["TrayResetPosition"] = "Скинути позицію оверлея",
        ["TraySettings"] = "Налаштування...",
        ["TrayDiagnostics"] = "Діагностика сенсорів...",
        ["TrayExit"] = "Вихід",
        ["TrayDisabled"] = "Вимк.",

        // Settings Window
        ["SettingsTitle"] = "WattPulse — Налаштування",
        ["SettingsSecPower"] = "Живлення та калібрування",
        ["SettingsOffsetTitle"] = "BaseSystemOffset (Вт)",
        ["SettingsOffsetDesc"] = "Екран, SSD, кулери, RAM та втрати VRM",
        ["SettingsCalibHint"] = "За стабільного навантаження поправка ≈ {0} Вт.",
        ["SettingsCalibApply"] = "Підставити",
        ["SettingsPdLimitTitle"] = "Ліміт порту USB-C PD / БЖ (Вт)",
        ["SettingsPdLimitDesc"] = "Підсвічувати «Вхід (AC/PD)» при наближенні до ліміту",
        ["SettingsIntervalTitle"] = "Інтервал оновлення (сек)",
        ["SettingsIntervalDesc"] = "Від 1 до 5 секунд (рекомендовано 2 с)",
        ["SettingsSmoothingTitle"] = "Згладжування потужності (сек)",
        ["SettingsSmoothingDesc"] = "Усереднення показників на живленні (0 = миттєво)",
        ["SettingsAlertThresholdTitle"] = "Поріг розряду на живленні (Вт)",
        ["SettingsAlertThresholdDesc"] = "Реагує, коли батарея сідає швидше за поріг",
        ["SettingsAlertDelayTitle"] = "Затримка червоної рамки (сек)",
        ["SettingsAlertDelayDesc"] = "Ігнорує короткі піки, сигналізує після вказаного часу",
        ["SettingsSecOverlay"] = "Оверлей та керування",
        ["SettingsHotkeyTitle"] = "Гаряча клавіша (показати/сховати)",
        ["SettingsHotkeyDesc"] = "Клікніть поле та натисніть комбінацію (напр. Ctrl+Shift+W)",
        ["SettingsHotkeyPressPrompt"] = "Натисніть комбінацію...",
        ["SettingsHotkeyClear"] = "Вимк.",
        ["SettingsScaleTitle"] = "Розмір оверлея",
        ["SettingsScaleCompact"] = "Компакт",
        ["SettingsScaleNormal"] = "Стандарт",
        ["SettingsScaleLarge"] = "Великий",
        ["SettingsOpacityTitle"] = "Непрозорість фону",
        ["SettingsBreakdown"] = "Показувати розбивку CPU / GPU під рядком «Система»",
        ["SettingsSnapEdges"] = "Примагнічувати оверлей до країв екрана",
        ["SettingsNotifyAlert"] = "Сповіщення в треї при тривалому розряді на живленні",
        ["SettingsSecGeneral"] = "Система та мова",
        ["SettingsLanguageTitle"] = "Мова інтерфейсу",
        ["SettingsStartHidden"] = "Запускати згорнутим у трей (приховати оверлей при старті)",
        ["SettingsAutostart"] = "Автозапуск із Windows (Планувальник завдань, без UAC)",
        ["SettingsReset"] = "Скинути",
        ["SettingsClose"] = "Закрити",
        ["SettingsCancel"] = "Скасувати",
        ["SettingsSave"] = "Зберегти",
        ["SettingsSavedToast"] = "Збережено",
        ["SettingsDiscard"] = "Не зберігати",
        ["SettingsUnsavedTitle"] = "Зберегти зміни?",
        ["SettingsUnsavedPrompt"] = "У вас є незбережені зміни. Зберегти їх перед закриттям?",

        // Settings Validation
        ["ValOffset"] = "BaseSystemOffset має бути числом від 0 до 100 Вт.",
        ["ValPdLimit"] = "Ліміт PD має бути числом від 10 до 300 Вт.",
        ["ValInterval"] = "Інтервал оновлення має бути від 1 до 5 секунд.",
        ["ValSmoothing"] = "Згладжування має бути від 0 до 20 секунд.",
        ["ValAlertThreshold"] = "Поріг розряду має бути від 0.5 до 50 Вт.",
        ["ValAlertDelay"] = "Затримка попередження має бути від 3 до 300 секунд.",
        ["ValHotkeyInvalid"] = "Некоректна комбінація. Додайте Ctrl, Alt, Shift або Win (або F1–F12).",
        ["ValHotkeyBusy"] = "Комбінація {0} зайнята іншою програмою — оберіть іншу.",

        // Diagnostics Window
        ["DiagTitle"] = "WattPulse — Діагностика сенсорів",
        ["DiagBadgeAdmin"] = "Права",
        ["DiagAdminYes"] = "Адміністратор",
        ["DiagAdminNo"] = "Обмежені",
        ["DiagBadgePawnIo"] = "PawnIO",
        ["DiagPawnIoMissing"] = "Не встановлено",
        ["DiagBadgeHotkey"] = "Клавіша",
        ["DiagHotkeyBusy"] = "Зайнята",
        ["DiagBadgeRam"] = "Пам'ять",
        ["DiagPawnIoWarn"] = "Драйвер PawnIO не встановлено. LibreHardwareMonitor 0.9.6 використовує підписаний PawnIO замість WinRing0 для читання Intel CPU Package Power (GPU та батарея працюють без нього).",
        ["DiagOpenPawnIo"] = "Відкрити pawnio.eu",
        ["DiagColType"] = "Тип",
        ["DiagColDevice"] = "Пристрій",
        ["DiagColCategory"] = "Категорія",
        ["DiagColSensor"] = "Сенсор",
        ["DiagColValue"] = "Значення",
        ["DiagRefresh"] = "Оновити",
        ["DiagCopy"] = "Копіювати звіт",
        ["DiagCopiedShort"] = "Скопійовано",
        ["DiagClose"] = "Закрити"
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        // App & Single Instance
        ["AlreadyRunning"] = "WattPulse is already running. Check the system tray icon or press {0}.",
        ["HotkeyConflictBalloonTitle"] = "WattPulse — Hotkey Conflict",
        ["HotkeyConflictBalloonBody"] = "Shortcut {0} is already used by another app. You can change it in Settings.",
        ["PawnIoBalloonTitle"] = "WattPulse — PawnIO Needed for CPU",
        ["PawnIoBalloonBody"] = "Install the signed PawnIO driver (pawnio.eu) to read Intel CPU Package Power. GPU and battery work right away.",
        ["DischargeAlertBalloonTitle"] = "WattPulse — Battery Draining on Power",
        ["DischargeAlertBalloonBody"] = "The battery is still draining with external power connected.",
        ["AutostartTitle"] = "WattPulse — Autostart",

        // Overlay HUD
        ["HudInputPd"] = "Input (AC/PD):",
        ["HudSystem"] = "System:",
        ["HudBattery"] = "Battery:",
        ["HudBatteryOnly"] = "0 W (Bat)",
        ["HudBreakdownBatterySource"] = "via EC",
        ["HudAlertWithEta"] = "Draining • {0}",
        ["HudAlertNoEta"] = "Draining on external power",
        ["PowerUnknown"] = "Power source unknown",
        ["NoCpu"] = "CPU unavailable • check PawnIO",
        ["NoGpu"] = "GPU power unavailable",
        ["NoBatteryRate"] = "Battery power unavailable",
        ["UncertainInput"] = "Inconsistent power readings",
        ["Remaining"] = "Remaining",
        ["CalibWait"] = "Calibration requires 15–20 s of stable load and complete sensor readings.",
        ["SaveError"] = "Could not save settings",
        ["ConfigRecovered"] = "Invalid settings. A backup was saved next to config.json.",
        ["PowerError"] = "Monitoring error. See the WattPulse log for details.",
        ["HudDragHintAlt"] = "Drag overlay to move",
        ["HudDragHintManual"] = "Drag to move • Right-click to lock",

        // Tray Tooltip & Flyout
        ["TrayTooltipDefault"] = "WattPulse — Power Monitor",
        ["TrayTooltipBatOnly"] = "Bat",
        ["TrayTooltipSys"] = "Sys",
        ["TrayTooltipBat"] = "Bat",
        ["TraySubtitleAc"] = "External Power Connected (AC / PD)",
        ["TraySubtitleBat"] = "Running on Battery",
        ["TrayCardPd"] = "AC/PD Input",
        ["TrayCardSystem"] = "System",
        ["TrayCardBattery"] = "Battery",
        ["TrayShowOverlay"] = "Show Overlay",
        ["TrayMoveOverlay"] = "Move Overlay Mode",
        ["TrayAutostart"] = "Start with Windows",
        ["TrayPdPresetLabel"] = "PD Limit",
        ["TrayLanguageLabel"] = "Language",
        ["TrayResetPosition"] = "Reset Overlay Position",
        ["TraySettings"] = "Settings...",
        ["TrayDiagnostics"] = "Sensor Diagnostics...",
        ["TrayExit"] = "Exit",
        ["TrayDisabled"] = "Off",

        // Settings Window
        ["SettingsTitle"] = "WattPulse — Settings",
        ["SettingsSecPower"] = "Power & Calibration",
        ["SettingsOffsetTitle"] = "BaseSystemOffset (W)",
        ["SettingsOffsetDesc"] = "Display, SSD, fans, RAM, and VRM conversion losses",
        ["SettingsCalibHint"] = "Stable on-battery offset ≈ {0} W.",
        ["SettingsCalibApply"] = "Apply",
        ["SettingsPdLimitTitle"] = "USB-C PD / Charger Limit (W)",
        ["SettingsPdLimitDesc"] = "Highlight AC/PD Input when approaching this wattage",
        ["SettingsIntervalTitle"] = "Polling Interval (sec)",
        ["SettingsIntervalDesc"] = "1 to 5 seconds (2 s recommended)",
        ["SettingsSmoothingTitle"] = "Power Smoothing (sec)",
        ["SettingsSmoothingDesc"] = "Power averaging on external power (0 = instant)",
        ["SettingsAlertThresholdTitle"] = "Drain Alert Threshold (W)",
        ["SettingsAlertThresholdDesc"] = "Triggers when battery drains faster than this on AC/PD",
        ["SettingsAlertDelayTitle"] = "Red Alert Delay (sec)",
        ["SettingsAlertDelayDesc"] = "Ignores brief spikes; alerts after sustained drain",
        ["SettingsSecOverlay"] = "Overlay & Controls",
        ["SettingsHotkeyTitle"] = "Global Hotkey (Show / Hide)",
        ["SettingsHotkeyDesc"] = "Click the box and press a combo (e.g. Ctrl+Shift+W)",
        ["SettingsHotkeyPressPrompt"] = "Press shortcut...",
        ["SettingsHotkeyClear"] = "Clear",
        ["SettingsScaleTitle"] = "Overlay Size",
        ["SettingsScaleCompact"] = "Compact",
        ["SettingsScaleNormal"] = "Normal",
        ["SettingsScaleLarge"] = "Large",
        ["SettingsOpacityTitle"] = "Background Opacity",
        ["SettingsBreakdown"] = "Show CPU / GPU breakdown under System row",
        ["SettingsSnapEdges"] = "Snap overlay magnetically to screen edges",
        ["SettingsNotifyAlert"] = "Tray notification on sustained drain while plugged in",
        ["SettingsSecGeneral"] = "System & Language",
        ["SettingsLanguageTitle"] = "Interface Language",
        ["SettingsStartHidden"] = "Start minimized to tray (overlay hidden on startup)",
        ["SettingsAutostart"] = "Start with Windows (Task Scheduler, no UAC prompt)",
        ["SettingsReset"] = "Reset",
        ["SettingsClose"] = "Close",
        ["SettingsCancel"] = "Cancel",
        ["SettingsSave"] = "Save",
        ["SettingsSavedToast"] = "Saved",
        ["SettingsDiscard"] = "Don't Save",
        ["SettingsUnsavedTitle"] = "Save changes?",
        ["SettingsUnsavedPrompt"] = "You have unsaved changes. Save them before closing?",

        // Settings Validation
        ["ValOffset"] = "BaseSystemOffset must be a number between 0 and 100 W.",
        ["ValPdLimit"] = "PD Limit must be a number between 10 and 300 W.",
        ["ValInterval"] = "Polling interval must be between 1 and 5 seconds.",
        ["ValSmoothing"] = "Smoothing window must be between 0 and 20 seconds.",
        ["ValAlertThreshold"] = "Drain alert threshold must be between 0.5 and 50 W.",
        ["ValAlertDelay"] = "Alert delay must be between 3 and 300 seconds.",
        ["ValHotkeyInvalid"] = "Invalid shortcut. Use Ctrl, Alt, Shift, or Win + key (or F1–F12).",
        ["ValHotkeyBusy"] = "Shortcut {0} is already used by another app — choose another.",

        // Diagnostics Window
        ["DiagTitle"] = "WattPulse — Sensor Diagnostics",
        ["DiagBadgeAdmin"] = "Privileges",
        ["DiagAdminYes"] = "Administrator",
        ["DiagAdminNo"] = "Standard",
        ["DiagBadgePawnIo"] = "PawnIO",
        ["DiagPawnIoMissing"] = "Not installed",
        ["DiagBadgeHotkey"] = "Hotkey",
        ["DiagHotkeyBusy"] = "Conflict",
        ["DiagBadgeRam"] = "Memory",
        ["DiagPawnIoWarn"] = "PawnIO driver is not installed. LibreHardwareMonitor 0.9.6 uses signed PawnIO instead of WinRing0 to read Intel CPU Package Power (GPU and battery work without it).",
        ["DiagOpenPawnIo"] = "Open pawnio.eu",
        ["DiagColType"] = "Type",
        ["DiagColDevice"] = "Device",
        ["DiagColCategory"] = "Category",
        ["DiagColSensor"] = "Sensor",
        ["DiagColValue"] = "Value",
        ["DiagRefresh"] = "Refresh",
        ["DiagCopy"] = "Copy Report",
        ["DiagCopiedShort"] = "Copied",
        ["DiagClose"] = "Close"
    };
}
