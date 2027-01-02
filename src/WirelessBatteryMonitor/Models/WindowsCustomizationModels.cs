using WirelessBatteryMonitor.Localization;
using System.Text.Json.Serialization;

namespace WirelessBatteryMonitor.Models;

public sealed class WindhawkInstallInfo
{
    public bool IsInstalled { get; init; }
    public bool IsPortable { get; init; }
    public bool IsServiceRunning { get; init; }
    public string InstallRoot { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string AppDataPath { get; init; } = string.Empty;
    public string RegistryRoot { get; init; } = @"HKLM\SOFTWARE\Windhawk";
    public string Version { get; init; } = string.Empty;
}

public sealed record ThemeChoiceItem(string Value, string DisplayName, string Hint = "")
{
    public override string ToString() => DisplayName;
}

public sealed class WindhawkModDescriptor
{
    public required string ModId { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string IconGlyph { get; init; }
    public required string FallbackVersion { get; init; }
    public required string DefaultInclude { get; init; }
    public string DefaultExclude { get; init; } = string.Empty;
    public string DefaultArchitecture { get; init; } = "x86-64";
    public required string RecommendedTheme { get; init; }
    public required string GuideUrl { get; init; }
    public IReadOnlyList<ThemeChoiceItem> Themes { get; init; } = Array.Empty<ThemeChoiceItem>();
}

public sealed class InstalledWindhawkModState
{
    public required string ModId { get; init; }
    public bool IsInstalled { get; init; }
    public bool IsEnabled { get; init; }
    public string InstalledVersion { get; init; } = string.Empty;
    public string LibraryFileName { get; init; } = string.Empty;
    public Dictionary<string, string> StringSettings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> IntSettings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WindhawkModOperation
{
    public string ModId { get; set; } = string.Empty;
    public bool Enable { get; set; }
    public bool Uninstall { get; set; }

    /// <summary>
    /// Optional staged precompiled x64 DLL path downloaded by the non-elevated UI process.
    /// When set, the elevated worker installs it into Engine\Mods\64\{TargetDllFileName} and removes older DLLs.
    /// </summary>
    public string? StagedDllPath { get; set; }
    public string? TargetDllFileName { get; set; }
    public string? StagedSourcePath { get; set; }

    public string Version { get; set; } = string.Empty;
    public string Include { get; set; } = string.Empty;
    public string Exclude { get; set; } = string.Empty;
    public string Architecture { get; set; } = "x86-64";

    public bool UpdateSettings { get; set; }
    public Dictionary<string, string> StringSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> IntSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WindhawkApplyPlan
{
    public bool IsPortable { get; set; }
    public string InstallRoot { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string AppDataPath { get; set; } = string.Empty;
    public string RegistryRoot { get; set; } = @"HKLM\SOFTWARE\Windhawk";
    public bool RestartExplorerAfter { get; set; }
    public List<WindhawkModOperation> Operations { get; set; } = new();
}

public sealed class WindhawkApplyResult
{
    public bool Success { get; set; }
    public int AppliedCount { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Authoritative catalog of the 5 Windows 11 customization modules &amp; curated themes
/// directly aligned with Ramen Software's official Windhawk styling repositories.
/// </summary>
public static class WindowsCustomizationCatalog
{
    public const string TaskbarStylerId = "windows-11-taskbar-styler";
    public const string StartMenuStylerId = "windows-11-start-menu-styler";
    public const string NotificationCenterStylerId = "windows-11-notification-center-styler";
    public const string TaskbarDockAnimationId = "taskbar-dock-animation";
    public const string FileExplorerStylerId = "windows-11-file-explorer-styler";

    public static readonly IReadOnlyList<ThemeChoiceItem> TaskbarThemes =
    [
        new("LiquidGlass2", UiText.Get("LiquidGlass 2 (рекомендуется)"), UiText.Get("Стеклянный macOS-стиль для тёмной темы Windows 11")),
        new("WindowGlass", "WindowGlass", UiText.Get("Классическое современное стекло")),
        new("WindowGlass_variant_Split", "WindowGlass (Split)", UiText.Get("Разделённые стеклянные островки")),
        new("WindowGlass_variant_FullLength", "WindowGlass (Full-Length)", UiText.Get("Сплошная стеклянная панель")),
        new("OS26_Liquid_Glass_variant_ClearMacDock", "OS26 Liquid Glass (Clear MacDock)", UiText.Get("Прозрачный компактный док")),
        new("OS26_Liquid_Glass_variant_DarkMacDock", "OS26 Liquid Glass (Dark MacDock)", UiText.Get("Тёмный стеклянный док")),
        new("TranslucentTaskbar", "TranslucentTaskbar", UiText.Get("Чистая полупрозрачная панель задач")),
        new("DockLike", "DockLike", UiText.Get("Плавающий док по центру")),
        new("FluentGlass", "FluentGlass", UiText.Get("Мягкое Fluent-стекло")),
        new("FrostyGlass", "FrostyGlass", UiText.Get("Морозное матовое стекло")),
        new("Fluid", "Fluid", UiText.Get("Плавный объёмный док")),
        new("TintedGlass", "TintedGlass", UiText.Get("Тонированное стекло")),
        new("Squircle", "Squircle", UiText.Get("Скруглённые плитки")),
        new("SimplyTransparent", "SimplyTransparent", UiText.Get("Полностью прозрачная панель")),
        new("", UiText.Get("Без темы (стандарт Windows)"), UiText.Get("Отключить визуальный стиль"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> StartMenuThemes =
    [
        new("LiquidGlass2", UiText.Get("LiquidGlass 2 (рекомендуется)"), UiText.Get("Стеклянный «Пуск» для Windows 11 24H2/25H2 (тёмная тема)")),
        new("WindowGlass", "WindowGlass", UiText.Get("Единый стеклянный стиль WindowGlass")),
        new("TranslucentStartMenu", "TranslucentStartMenu", UiText.Get("Полупрозрачное меню «Пуск»")),
        new("OS26 Tahoe App Launcher_variant_DarkCenter", "OS26 Tahoe Launcher (Dark)", UiText.Get("Тёмный стеклянный лаунчер по центру")),
        new("OS26 Tahoe App Launcher_variant_ClearCenter", "OS26 Tahoe Launcher (Clear)", UiText.Get("Прозрачный лаунчер по центру")),
        new("FrostyGlass", "FrostyGlass", UiText.Get("Матовое стекло")),
        new("Fluid", "Fluid", UiText.Get("Объёмный стеклянный стиль Fluid")),
        new("TintedGlass", "TintedGlass", UiText.Get("Тонированное стекло")),
        new("NoRecommendedSection", "NoRecommendedSection", UiText.Get("Убирает блок «Рекомендуем»")),
        new("SideBySide2", "SideBySide 2", UiText.Get("Закреплённые и все приложения рядом")),
        new("Fluent2Inspired", "Fluent 2 Inspired", UiText.Get("Чистый Fluent Design 2")),
        new("Borderless", "Borderless", UiText.Get("Минимализм без рамок")),
        new("", UiText.Get("Без темы (стандарт Windows)"), UiText.Get("Отключить визуальный стиль"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> NotificationCenterThemes =
    [
        new("WindowGlass", UiText.Get("WindowGlass (рекомендуется)"), UiText.Get("Современное полукомпактное стекло для уведомлений и быстрых настроек")),
        new("WindowGlass_variant_alternative", "WindowGlass (Alternative)", UiText.Get("Альтернативный вариант WindowGlass")),
        new("LiquidGlass", "LiquidGlass", UiText.Get("Прозрачное стекло LiquidGlass")),
        new("OS26 Tahoe Glass", "OS26 Tahoe Glass", UiText.Get("Стекло в стиле OS26 Tahoe")),
        new("TranslucentShell", "TranslucentShell", UiText.Get("Полупрозрачный центр уведомлений")),
        new("FrostyGlass", "FrostyGlass", UiText.Get("Морозное матовое стекло")),
        new("Fluid", "Fluid", UiText.Get("Плавный стеклянный стиль")),
        new("TintedGlass", "TintedGlass", UiText.Get("Тонированное стекло")),
        new("BetterControl11", "BetterControl 11", UiText.Get("Улучшенная панель быстрых действий")),
        new("Unified", "Unified", UiText.Get("Объединённый центр управления")),
        new("", UiText.Get("Без темы (стандарт Windows)"), UiText.Get("Отключить визуальный стиль"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> NotificationGlassBackdrops =
    [
        new("", UiText.Get("По умолчанию темы")),
        new("Background=$Glass", UiText.Get("Glass — чистое стекло")),
        new("Background=$Translucent", UiText.Get("Translucent — лёгкая прозрачность")),
        new("Background=$Frosted", UiText.Get("Frosted — матовое стекло")),
        new("Background=$Acrylic", UiText.Get("Acrylic — классический акрил"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> FileExplorerThemes =
    [
        new("LiquidGlass", UiText.Get("LiquidGlass (рекомендуется)"), UiText.Get("Прозрачный стеклянный Проводник (рекомендуется с эффектом Blur)")),
        new("WindowGlass", "WindowGlass", UiText.Get("Стеклянный Проводник в стиле WindowGlass")),
        new("OS26 Liquid Glass", "OS26 Liquid Glass", UiText.Get("Стиль OS26 Liquid Glass")),
        new("OS26 Liquid Glass_variant_Compact", "OS26 Liquid Glass (Compact)", UiText.Get("Компактный OS26 Liquid Glass")),
        new("Translucent Explorer11", "Translucent Explorer 11", UiText.Get("Полупрозрачный Проводник")),
        new("MicaBar", "MicaBar", UiText.Get("Чистая верхняя панель Mica")),
        new("TintedGlass", "TintedGlass", UiText.Get("Тонированное стекло")),
        new("Float", "Float", UiText.Get("Плавающие вкладки и панели")),
        new("Minimal Explorer11", "Minimal Explorer 11", UiText.Get("Ультраминималистичный Проводник")),
        new("Compact Explorer11", "Compact Explorer 11", UiText.Get("Компактная шапка Проводника")),
        new("", UiText.Get("Без темы (стандарт Windows)"), UiText.Get("Отключить визуальный стиль"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> FileExplorerBackdropEffects =
    [
        new("acrylicblur", UiText.Get("Blur — AccentBlurBehind (для LiquidGlass)")),
        new("acrylic", UiText.Get("Acrylic (Акрил)")),
        new("mica", "Mica"),
        new("micaAlt", "Mica Alt"),
        new("", UiText.Get("По умолчанию темы")),
        new("default", UiText.Get("Стандарт Windows")),
        new("none", UiText.Get("Без прозрачности"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> DockAnimationCurves =
    [
        new("0", UiText.Get("Косинус — плавная (рекомендуется)")),
        new("1", UiText.Get("Линейная — равномерная")),
        new("2", UiText.Get("Экспоненциальная — резкая и отзывчивая"))
    ];

    public static readonly IReadOnlyList<ThemeChoiceItem> DockExcludeSystemModes =
    [
        new("3", UiText.Get("Только приложения (рекомендуется)")),
        new("2", UiText.Get("Без Пуска, Поиска и Виджетов")),
        new("1", UiText.Get("Исключить только кнопку «Пуск»")),
        new("0", UiText.Get("Анимировать все кнопки"))
    ];

    public static readonly IReadOnlyList<WindhawkModDescriptor> AllMods =
    [
        new WindhawkModDescriptor
        {
            ModId = TaskbarStylerId,
            Title = UiText.Get("Панель задач (Taskbar Styler)"),
            Subtitle = UiText.Get("Стеклянная панель задач в стиле LiquidGlass 2 — плавающий док, прозрачные всплывающие окна и аккуратный трей"),
            IconGlyph = "\uE75B",
            FallbackVersion = "1.11.2",
            DefaultInclude = "explorer.exe",
            RecommendedTheme = "LiquidGlass2",
            GuideUrl = "https://github.com/ramensoftware/windows-11-taskbar-styling-guide/blob/main/Themes/LiquidGlass2/README.md",
            Themes = TaskbarThemes
        },
        new WindhawkModDescriptor
        {
            ModId = StartMenuStylerId,
            Title = UiText.Get("Меню «Пуск» (Start Menu Styler)"),
            Subtitle = UiText.Get("Стиль LiquidGlass 2 — прозрачное стекло и мягкое размытие для нового меню «Пуск» Windows 11 (24H2/25H2)"),
            IconGlyph = "\uE71D",
            FallbackVersion = "1.8",
            DefaultInclude = "StartMenuExperienceHost.exe|SearchHost.exe|SearchApp.exe",
            RecommendedTheme = "LiquidGlass2",
            GuideUrl = "https://github.com/ramensoftware/windows-11-start-menu-styling-guide/blob/main/Themes/LiquidGlass2/README.md",
            Themes = StartMenuThemes
        },
        new WindhawkModDescriptor
        {
            ModId = NotificationCenterStylerId,
            Title = UiText.Get("Центр уведомлений (Notification Center Styler)"),
            Subtitle = UiText.Get("Стиль WindowGlass — полукомпактное стекло для уведомлений, календаря и панели быстрых настроек"),
            IconGlyph = "\uE91C",
            FallbackVersion = "1.8",
            DefaultInclude = "ShellExperienceHost.exe|ShellHost.exe",
            RecommendedTheme = "WindowGlass",
            GuideUrl = "https://github.com/ramensoftware/windows-11-notification-center-styling-guide/blob/main/Themes/WindowGlass/README.md",
            Themes = NotificationCenterThemes
        },
        new WindhawkModDescriptor
        {
            ModId = TaskbarDockAnimationId,
            Title = UiText.Get("Анимация дока панели задач (Taskbar Dock Animation)"),
            Subtitle = UiText.Get("Плавное увеличение и мягкое разведение иконок на панели задач при наведении курсора, как в macOS Dock"),
            IconGlyph = "\uE945",
            FallbackVersion = "1.9.2",
            DefaultInclude = "explorer.exe",
            RecommendedTheme = "",
            GuideUrl = "https://windhawk.net/mods/taskbar-dock-animation"
        },
        new WindhawkModDescriptor
        {
            ModId = FileExplorerStylerId,
            Title = UiText.Get("Проводник Windows 11 (File Explorer Styler)"),
            Subtitle = UiText.Get("Стиль LiquidGlass + фоновое размытие AccentBlurBehind для вкладок, адресной строки и окон Проводника"),
            IconGlyph = "\uEC50",
            FallbackVersion = "1.7.2",
            DefaultInclude = "explorer.exe",
            RecommendedTheme = "LiquidGlass",
            GuideUrl = "https://github.com/ramensoftware/windows-11-file-explorer-styling-guide/blob/main/Themes/LiquidGlass/README.md",
            Themes = FileExplorerThemes
        }
    ];

    public static WindhawkModDescriptor GetDescriptor(string modId) =>
        AllMods.First(m => string.Equals(m.ModId, modId, StringComparison.OrdinalIgnoreCase));
}
