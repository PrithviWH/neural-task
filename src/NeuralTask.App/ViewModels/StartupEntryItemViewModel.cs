using System;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using NeuralTask.App.Services;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;

namespace NeuralTask.App.ViewModels;

public class StartupEntryItemViewModel : ViewModelBase
{
    private readonly StartupEntry _entry;
    private readonly IStartupScoreEngine _engine;
    private readonly Action<string, bool> _onStatusNotification;
    private bool _isExpanded;
    private ImageSource? _icon;

    public StartupEntry Entry => _entry;

    public string Id => _entry.Id;
    public string Name => _entry.Name;
    public string Command => _entry.Command;
    public string? ExecutablePath => _entry.ExecutablePath;
    public string Location => _entry.Location;
    public StartupSourceType SourceType => _entry.SourceType;

    public ImageSource? Icon
    {
        get
        {
            if (_icon == null && !string.IsNullOrWhiteSpace(ExecutablePath))
            {
                _icon = ProcessIconCache.GetIcon(ExecutablePath, loaded =>
                {
                    _icon = loaded;
                    OnPropertyChanged(nameof(Icon));
                    OnPropertyChanged(nameof(HasIcon));
                });
            }
            return _icon;
        }
    }

    public bool HasIcon => Icon != null;

    public string CleanExecutableName => !string.IsNullOrWhiteSpace(ExecutablePath)
        ? Path.GetFileName(ExecutablePath)
        : "App Binary";

    public string SourceTypeDisplay => _entry.SourceType switch
    {
        StartupSourceType.RegistryRunCurrentUser => "User registry (HKCU)",
        StartupSourceType.RegistryRunLocalMachine => "System registry (HKLM)",
        StartupSourceType.StartupFolderCurrentUser or StartupSourceType.StartupFolderUser => "Startup folder (User)",
        StartupSourceType.StartupFolderLocalMachine or StartupSourceType.StartupFolderCommon => "Startup folder (All users)",
        StartupSourceType.ScheduledTask => "Scheduled task",
        StartupSourceType.OtherUnsupported => "Unsupported mechanism",
        _ => "Other startup"
    };

    public string SourceTypeBadgeText => _entry.SourceType switch
    {
        StartupSourceType.RegistryRunCurrentUser => "HKCU Registry",
        StartupSourceType.RegistryRunLocalMachine => "HKLM System",
        StartupSourceType.StartupFolderCurrentUser or StartupSourceType.StartupFolderUser => "User Folder",
        StartupSourceType.StartupFolderLocalMachine or StartupSourceType.StartupFolderCommon => "Common Folder",
        StartupSourceType.ScheduledTask => "Scheduled Task",
        StartupSourceType.OtherUnsupported => "Unsupported",
        _ => "Other"
    };

    public bool IsEnabled
    {
        get => _entry.IsEnabled;
        set
        {
            if (_entry.IsEnabled != value)
            {
                var result = _engine.ModifyEntryStatus(_entry, value);
                OnPropertyChanged();
                _onStatusNotification(result.Message, !result.Success);
            }
        }
    }

    public int? AssociatedPid => _entry.AssociatedPid;
    public bool IsRunning => _entry.AssociatedPid.HasValue;
    public string RunningDisplay => _entry.AssociatedPid.HasValue ? $"PID {_entry.AssociatedPid.Value}" : string.Empty;

    public int Score => _entry.Score?.TotalScore ?? 0;
    public double TimeScore => _entry.Score?.TimeScore ?? 0.0;
    public double ResourceScore => _entry.Score?.ResourceScore ?? 0.0;
    public double TimeContributionPercent => _entry.Score?.TimeContributionPercent ?? 50.0;
    public double ResourceContributionPercent => _entry.Score?.ResourceContributionPercent ?? 50.0;

    public double TimeBarWidth => Math.Max(2.0, Math.Round(180.0 * (TimeContributionPercent / 100.0), 1));
    public double ResourceBarWidth => Math.Max(2.0, Math.Round(180.0 * (ResourceContributionPercent / 100.0), 1));

    public double? ActiveDurationSeconds => _entry.Score?.ActiveDurationSeconds;
    public double? BootDelaySeconds => _entry.Score?.BootDelaySeconds;
    public double? CpuTimeSeconds => _entry.Score?.CpuTimeSeconds;
    public long? IoBytes => _entry.Score?.IoBytes;

    public string ActiveDurationDisplay => ActiveDurationSeconds.HasValue
        ? $"{ActiveDurationSeconds.Value:0.0}s active"
        : "— (Estimated)";

    public string BootDelayDisplay => BootDelaySeconds.HasValue
        ? $"Boot delay: {BootDelaySeconds.Value:0.0}s"
        : "Boot delay: —";

    public string CpuTimeDisplay => CpuTimeSeconds.HasValue
        ? $"{CpuTimeSeconds.Value:0.00}s"
        : "— (Estimated)";

    public string IoDisplay
    {
        get
        {
            if (!IoBytes.HasValue)
                return "— (Estimated)";

            double mb = IoBytes.Value / (1024.0 * 1024.0);
            return mb < 1.0 ? $"{mb:0.00} MB" : $"{mb:0.0} MB";
        }
    }

    public StartupScoreOrigin Origin => _entry.Score?.Origin ?? StartupScoreOrigin.Estimated;

    public string OriginDisplay => Origin switch
    {
        StartupScoreOrigin.Measured => "MEASURED",
        StartupScoreOrigin.Unavailable => "UNAVAILABLE",
        _ => "ESTIMATED"
    };

    public StartupScoreConfidence Confidence => _entry.Score?.Confidence ?? StartupScoreConfidence.Low;

    public string ConfidenceDisplay => Confidence switch
    {
        StartupScoreConfidence.High => "High Confidence",
        StartupScoreConfidence.Medium => "Medium Confidence",
        StartupScoreConfidence.Low => "Low Confidence",
        _ => "No Data"
    };

    public string Methodology => _entry.Score?.Methodology ?? "Static Footprint Heuristic";

    public System.Collections.Generic.IReadOnlyList<string> ScoringFactors =>
        _entry.Score?.ScoringFactors ?? System.Array.Empty<string>();

    public bool HasScoringFactors => ScoringFactors.Count > 0;

    private static Brush ResolveThemeBrush(string key, Brush fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }
        return fallback;
    }

    public Brush OriginBadgeBrush
    {
        get
        {
            return Origin switch
            {
                StartupScoreOrigin.Measured => ResolveThemeBrush("BrushAccentSecondary", new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))),
                StartupScoreOrigin.Unavailable => ResolveThemeBrush("BrushTextTertiary", new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))),
                _ => ResolveThemeBrush("BrushAccentWarning", new SolidColorBrush(Color.FromRgb(0xF0, 0xA9, 0x4E)))
            };
        }
    }

    public Brush OriginBadgeBackground
    {
        get
        {
            return Origin switch
            {
                StartupScoreOrigin.Measured => ResolveThemeBrush("BrushAccentSecondarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x10, 0xB9, 0x81))),
                StartupScoreOrigin.Unavailable => ResolveThemeBrush("BrushBadgeBackground", new SolidColorBrush(Color.FromArgb(0x22, 0x94, 0xA3, 0xB8))),
                _ => ResolveThemeBrush("BrushAccentWarningSoft", new SolidColorBrush(Color.FromArgb(0x22, 0xF0, 0xA9, 0x4E)))
            };
        }
    }

    public Brush ConfidenceBadgeBrush
    {
        get
        {
            return Confidence switch
            {
                StartupScoreConfidence.High => ResolveThemeBrush("BrushAccentSecondary", new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))),
                StartupScoreConfidence.Medium => ResolveThemeBrush("BrushAccentPrimary", new SolidColorBrush(Color.FromRgb(0x83, 0x89, 0xFF))),
                StartupScoreConfidence.Low => ResolveThemeBrush("BrushAccentWarning", new SolidColorBrush(Color.FromRgb(0xF0, 0xA9, 0x4E))),
                _ => ResolveThemeBrush("BrushTextTertiary", new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)))
            };
        }
    }

    public Brush ConfidenceBadgeBackground
    {
        get
        {
            return Confidence switch
            {
                StartupScoreConfidence.High => ResolveThemeBrush("BrushAccentSecondarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x10, 0xB9, 0x81))),
                StartupScoreConfidence.Medium => ResolveThemeBrush("BrushAccentPrimarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x83, 0x89, 0xFF))),
                StartupScoreConfidence.Low => ResolveThemeBrush("BrushAccentWarningSoft", new SolidColorBrush(Color.FromArgb(0x22, 0xF0, 0xA9, 0x4E))),
                _ => ResolveThemeBrush("BrushBadgeBackground", new SolidColorBrush(Color.FromArgb(0x22, 0x94, 0xA3, 0xB8)))
            };
        }
    }

    public string ImpactRating => _entry.Score?.ImpactRating ?? "Minimal";
    public string Summary => _entry.Score?.Summary ?? "No background boot overhead detected.";

    public Brush ImpactBrush
    {
        get
        {
            return Score switch
            {
                >= 80 => ResolveThemeBrush("BrushAccentDanger", new SolidColorBrush(Color.FromRgb(0xF2, 0x77, 0x7C))),
                >= 60 => ResolveThemeBrush("BrushAccentWarning", new SolidColorBrush(Color.FromRgb(0xF0, 0xA9, 0x4E))),
                >= 40 => ResolveThemeBrush("BrushAccentPrimary", new SolidColorBrush(Color.FromRgb(0x83, 0x89, 0xFF))),
                >= 20 => ResolveThemeBrush("BrushAccentSecondary", new SolidColorBrush(Color.FromRgb(0x2D, 0xD4, 0xC6))),
                _ => ResolveThemeBrush("BrushAccentSecondary", new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)))
            };
        }
    }

    public Brush ImpactBadgeBackground
    {
        get
        {
            return Score switch
            {
                >= 80 => ResolveThemeBrush("BrushAccentDangerSoft", new SolidColorBrush(Color.FromArgb(0x22, 0xF2, 0x77, 0x7C))),
                >= 60 => ResolveThemeBrush("BrushAccentWarningSoft", new SolidColorBrush(Color.FromArgb(0x22, 0xF0, 0xA9, 0x4E))),
                >= 40 => ResolveThemeBrush("BrushAccentPrimarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x83, 0x89, 0xFF))),
                >= 20 => ResolveThemeBrush("BrushAccentSecondarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x2D, 0xD4, 0xC6))),
                _ => ResolveThemeBrush("BrushAccentSecondarySoft", new SolidColorBrush(Color.FromArgb(0x22, 0x10, 0xB9, 0x81)))
            };
        }
    }

    public Brush ImpactBadgeForeground => ImpactBrush;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public ICommand ToggleExpandCommand { get; }

    public StartupEntryItemViewModel(
        StartupEntry entry,
        IStartupScoreEngine engine,
        Action<string, bool> onStatusNotification)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _onStatusNotification = onStatusNotification ?? throw new ArgumentNullException(nameof(onStatusNotification));

        ToggleExpandCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }
}
