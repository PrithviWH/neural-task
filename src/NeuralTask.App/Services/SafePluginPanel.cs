using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Fault-isolated host wrapper for external <see cref="INeuralTaskPanel"/> instances.
/// Caches metadata defensively, intercepts all lifecycle and telemetry exceptions,
/// enforces retry ceilings, and isolates event subscribers from cascading failures.
/// </summary>
public class SafePluginPanel : IDisposable
{
    public const int MaxRetryAttempts = 3;

    private readonly INeuralTaskPanel? _inner;
    private Grid? _containerGrid;
    private FrameworkElement? _userView;
    private Border? _faultView;
    private int _retryCount;

    public string Id { get; }
    public string Title { get; private set; }
    public string Description { get; private set; }
    public string IconGeometry { get; private set; }
    public int Order { get; private set; }
    public string? AssemblyPath { get; }

    public PluginManifest? Manifest { get; }
    public PluginTrustLevel TrustLevel { get; set; } = PluginTrustLevel.Trusted;

    public bool IsEnabled { get; set; } = true;
    public bool IsFaulted { get; private set; }
    public string? LastErrorMessage { get; private set; }
    public int RetryCount => _retryCount;
    public bool IsPermanentlyDisabled => _retryCount >= MaxRetryAttempts;

    public event Action<SafePluginPanel>? FaultOccurred;
    public event Action<SafePluginPanel>? StateChanged;
    public event Action<SafePluginPanel>? ApprovalRequested;

    public SafePluginPanel(
        INeuralTaskPanel? inner,
        string? assemblyPath = null,
        PluginManifest? manifest = null,
        PluginTrustLevel trustLevel = PluginTrustLevel.Trusted)
    {
        _inner = inner;
        AssemblyPath = assemblyPath;
        Manifest = manifest;
        TrustLevel = trustLevel;

        // 1. Safely extract and defensively cache Id
        string extractedId = manifest?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(extractedId) && inner != null)
        {
            try
            {
                extractedId = inner.Id ?? string.Empty;
            }
            catch (Exception ex)
            {
                RecordFault("Metadata.Id", ex);
                extractedId = $"faulted-plugin-{Guid.NewGuid().ToString("N")[..8]}";
            }
        }
        Id = !string.IsNullOrWhiteSpace(extractedId) ? extractedId : $"unknown-plugin-{Guid.NewGuid().ToString("N")[..8]}";

        // 2. Safely extract and defensively cache Title
        string extractedTitle = manifest?.Name ?? string.Empty;
        if (string.IsNullOrWhiteSpace(extractedTitle) && inner != null)
        {
            try
            {
                extractedTitle = inner.Title ?? string.Empty;
            }
            catch (Exception ex)
            {
                RecordFault("Metadata.Title", ex);
                extractedTitle = "[Faulted Plugin]";
            }
        }
        Title = !string.IsNullOrWhiteSpace(extractedTitle) ? extractedTitle : "[Untitled Plugin]";

        // 3. Safely extract and defensively cache Description
        string extractedDesc = manifest?.Description ?? string.Empty;
        if (string.IsNullOrWhiteSpace(extractedDesc) && inner != null)
        {
            try
            {
                extractedDesc = inner.Description ?? string.Empty;
            }
            catch (Exception ex)
            {
                RecordFault("Metadata.Description", ex);
                extractedDesc = "Plugin description unavailable due to fault.";
            }
        }
        Description = extractedDesc;

        // 4. Safely extract and defensively cache IconGeometry
        string extractedGeo = "M 0,0 L 1,1";
        if (inner != null)
        {
            try
            {
                extractedGeo = inner.IconGeometry ?? "M 0,0 L 1,1";
            }
            catch (Exception ex)
            {
                RecordFault("Metadata.IconGeometry", ex);
                extractedGeo = "M 0,0 L 1,1";
            }
        }
        IconGeometry = !string.IsNullOrWhiteSpace(extractedGeo) ? extractedGeo : "M 0,0 L 1,1";

        // 5. Safely extract and defensively cache Order
        int extractedOrder = 100;
        if (inner != null)
        {
            try
            {
                extractedOrder = inner.Order;
            }
            catch (Exception ex)
            {
                RecordFault("Metadata.Order", ex);
                extractedOrder = 999;
            }
        }
        Order = extractedOrder;
    }

    /// <summary>
    /// Safely invokes Initialize() on the underlying plugin, enforcing trust gates.
    /// </summary>
    public bool InitializeSafe()
    {
        if (IsFaulted) return false;

        if (TrustLevel == PluginTrustLevel.Tampered)
        {
            RecordFault("Initialize", new InvalidOperationException("Plugin failed SHA-256 integrity check and cannot be initialized."));
            return false;
        }

        if (TrustLevel == PluginTrustLevel.Unverified)
        {
            RecordFault("Initialize", new InvalidOperationException("Plugin is unverified. User approval is required before execution."));
            return false;
        }

        if (_inner == null)
        {
            RecordFault("Initialize", new InvalidOperationException("Plugin instance has not been instantiated."));
            return false;
        }

        try
        {
            _inner.Initialize();
            return true;
        }
        catch (Exception ex)
        {
            RecordFault("Initialize", ex);
            return false;
        }
    }

    /// <summary>
    /// Returns the UI view container for this panel. If the plugin has faulted,
    /// a failure HUD banner is displayed in place of the plugin view.
    /// </summary>
    public FrameworkElement GetOrCreateView()
    {
        _containerGrid ??= new Grid();
        _containerGrid.Children.Clear();

        if (TrustLevel == PluginTrustLevel.Tampered)
        {
            _faultView = BuildTamperedView();
            _containerGrid.Children.Add(_faultView);
            return _containerGrid;
        }

        if (TrustLevel == PluginTrustLevel.Unverified)
        {
            _faultView = BuildUnverifiedView();
            _containerGrid.Children.Add(_faultView);
            return _containerGrid;
        }

        if (IsFaulted)
        {
            _faultView = BuildFaultView();
            _containerGrid.Children.Add(_faultView);
            return _containerGrid;
        }

        if (_inner == null)
        {
            RecordFault("CreateView", new InvalidOperationException("No plugin instance available to render view."));
            _faultView = BuildFaultView();
            _containerGrid.Children.Add(_faultView);
            return _containerGrid;
        }

        try
        {
            _userView ??= _inner.CreateView();
            _containerGrid.Children.Add(_userView);
        }
        catch (Exception ex)
        {
            RecordFault("CreateView", ex);
            _faultView = BuildFaultView();
            _containerGrid.Children.Add(_faultView);
        }

        return _containerGrid;
    }

    /// <summary>
    /// Safely dispatches a telemetry tick to the underlying plugin.
    /// </summary>
    public void OnTelemetryTickSafe(PluginTelemetryContext? context)
    {
        if (IsFaulted || !IsEnabled || _inner == null) return;
        if (TrustLevel == PluginTrustLevel.Unverified || TrustLevel == PluginTrustLevel.Tampered) return;

        try
        {
            _inner.OnTelemetryTick(context);
        }
        catch (Exception ex)
        {
            RecordFault("OnTelemetryTick", ex);

            // Switch UI container to fault view on the dispatcher thread if needed
            if (_containerGrid != null)
            {
                if (_containerGrid.Dispatcher.CheckAccess())
                {
                    SwitchToFaultView();
                }
                else
                {
                    _containerGrid.Dispatcher.BeginInvoke(SwitchToFaultView);
                }
            }
        }
    }

    /// <summary>
    /// Attempts to recover a faulted panel by clearing the fault state and re-initializing.
    /// Enforces a hard retry limit to avoid infinite failure loops.
    /// </summary>
    public bool Retry()
    {
        if (IsPermanentlyDisabled)
        {
            LastErrorMessage = $"Maximum retry limit ({MaxRetryAttempts}) exceeded. Plugin is permanently locked out.";
            RaiseStateChanged();
            return false;
        }

        _retryCount++;
        IsFaulted = false;
        LastErrorMessage = null;
        _userView = null;

        var initSuccess = InitializeSafe();
        if (initSuccess)
        {
            GetOrCreateView();
            RaiseStateChanged();
            return true;
        }

        if (_retryCount >= MaxRetryAttempts)
        {
            LastErrorMessage = $"Maximum retry limit ({MaxRetryAttempts}) exceeded. Plugin is permanently locked out.";
            RaiseStateChanged();
        }

        return false;
    }

    private void RecordFault(string phase, Exception ex)
    {
        IsFaulted = true;
        LastErrorMessage = $"[{phase}] {ex.GetType().Name}: {SanitizeErrorMessage(ex.Message)}";
        RaiseFaultOccurred();
        RaiseStateChanged();
    }

    private static string SanitizeErrorMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Unknown exception occurred.";
        var sanitized = message.Replace(Environment.UserName, "[USER]", StringComparison.OrdinalIgnoreCase);
        return sanitized.Length > 500 ? sanitized[..500] + "..." : sanitized;
    }

    private void SwitchToFaultView()
    {
        if (_containerGrid == null) return;
        _containerGrid.Children.Clear();
        _faultView = BuildFaultView();
        _containerGrid.Children.Add(_faultView);
    }

    private void RaiseFaultOccurred()
    {
        var handlers = FaultOccurred?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<SafePluginPanel>)handler)(this);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SafePluginPanel] FaultOccurred subscriber threw: {ex.Message}");
            }
        }
    }

    private void RaiseStateChanged()
    {
        var handlers = StateChanged?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<SafePluginPanel>)handler)(this);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SafePluginPanel] StateChanged subscriber threw: {ex.Message}");
            }
        }
    }

    private void RaiseApprovalRequested()
    {
        var handlers = ApprovalRequested?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<SafePluginPanel>)handler)(this);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SafePluginPanel] ApprovalRequested subscriber threw: {ex.Message}");
            }
        }
    }

    private Border BuildFaultView()
    {
        var border = new Border
        {
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(24),
            Padding = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 640
        };
        border.SetResourceReference(Border.BackgroundProperty, "BrushSurface");
        border.SetResourceReference(Border.BorderBrushProperty, "BrushAccentDanger");

        var stack = new StackPanel { Orientation = Orientation.Vertical };

        // Header Pip & Title
        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var pip = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        pip.SetResourceReference(Border.BackgroundProperty, "BrushAccentDanger");

        var titleText = new TextBlock
        {
            Text = $"PLUGIN FAULT // {Title.ToUpperInvariant()}",
            FontSize = 14,
            FontWeight = FontWeights.Bold
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentDanger");
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");

        headerPanel.Children.Add(pip);
        headerPanel.Children.Add(titleText);
        stack.Children.Add(headerPanel);

        // Subtitle / Identifier
        var idText = new TextBlock
        {
            Text = $"ID: {Id}   |   SOURCE: {System.IO.Path.GetFileName(AssemblyPath ?? "memory")}",
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 16)
        };
        idText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextTertiary");
        idText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");
        stack.Children.Add(idText);

        // Explanation
        var descText = new TextBlock
        {
            Text = "The plugin encountered an unhandled exception during execution and has been isolated to protect the host monitoring subsystem.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        descText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
        descText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyUI");
        stack.Children.Add(descText);

        // Error Detail Box
        var errorBox = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 20)
        };
        errorBox.SetResourceReference(Border.BackgroundProperty, "BrushAccentDangerSoft");
        errorBox.SetResourceReference(Border.BorderBrushProperty, "BrushAccentDanger");

        var errorText = new TextBlock
        {
            Text = LastErrorMessage ?? "Unknown exception.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        errorText.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentDanger");
        errorText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");
        errorBox.Child = errorText;
        stack.Children.Add(errorBox);

        // Action Buttons Row
        var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        if (!IsPermanentlyDisabled)
        {
            int remaining = MaxRetryAttempts - _retryCount;
            var retryBtn = new Button
            {
                Content = $"[ 🔄 RETRY INITIALIZATION ({remaining} LEFT) ]",
                Padding = new Thickness(16, 6, 16, 6),
                Margin = new Thickness(0, 0, 12, 0),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            retryBtn.SetResourceReference(Button.BackgroundProperty, "BrushAccentPrimary");
            retryBtn.SetResourceReference(Button.ForegroundProperty, "BrushButtonTextOnAccent");
            retryBtn.SetResourceReference(Button.BorderBrushProperty, "BrushAccentPrimary");

            retryBtn.Click += (_, _) => Retry();
            buttonPanel.Children.Add(retryBtn);
        }
        else
        {
            var lockedTextBlock = new TextBlock
            {
                Text = "[ 🔒 PERMANENTLY LOCKED OUT ]",
                FontSize = 11
            };
            lockedTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentDanger");
            lockedTextBlock.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");

            var lockedText = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 12, 0),
                Child = lockedTextBlock
            };
            lockedText.SetResourceReference(Border.BackgroundProperty, "BrushAccentDangerSoft");
            lockedText.SetResourceReference(Border.BorderBrushProperty, "BrushAccentDanger");

            buttonPanel.Children.Add(lockedText);
        }

        var disableBtn = new Button
        {
            Content = "[ 🚫 DISABLE PANEL ]",
            Padding = new Thickness(16, 6, 16, 6),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        disableBtn.SetResourceReference(Button.BackgroundProperty, "BrushSurfaceRaised");
        disableBtn.SetResourceReference(Button.ForegroundProperty, "BrushAccentDanger");
        disableBtn.SetResourceReference(Button.BorderBrushProperty, "BrushBorderSubtle");

        disableBtn.Click += (_, _) =>
        {
            IsEnabled = false;
            RaiseStateChanged();
        };

        buttonPanel.Children.Add(disableBtn);
        stack.Children.Add(buttonPanel);

        border.Child = stack;
        return border;
    }

    private Border BuildUnverifiedView()
    {
        var border = new Border
        {
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(24),
            Padding = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 640
        };
        border.SetResourceReference(Border.BackgroundProperty, "BrushSurface");
        border.SetResourceReference(Border.BorderBrushProperty, "BrushAccentWarning");

        var stack = new StackPanel { Orientation = Orientation.Vertical };

        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var pip = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        pip.SetResourceReference(Border.BackgroundProperty, "BrushAccentWarning");

        var titleText = new TextBlock
        {
            Text = $"APPROVAL REQUIRED // {Title.ToUpperInvariant()}",
            FontSize = 14,
            FontWeight = FontWeights.Bold
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentWarning");
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");

        headerPanel.Children.Add(pip);
        headerPanel.Children.Add(titleText);
        stack.Children.Add(headerPanel);

        var idText = new TextBlock
        {
            Text = $"ID: {Id}   |   PUBLISHER: {Manifest?.Publisher ?? "Unknown"}   |   VERSION: {Manifest?.Version ?? "0.0.0"}",
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 16)
        };
        idText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextTertiary");
        idText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");
        stack.Children.Add(idText);

        var descText = new TextBlock
        {
            Text = "This plugin was discovered in the extension folder but has not been verified or approved by you. NeuralTask isolates unapproved plugins to prevent untrusted code execution.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        descText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
        descText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyUI");
        stack.Children.Add(descText);

        var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        var approveBtn = new Button
        {
            Content = "[ ✔ APPROVE & ENABLE ]",
            Padding = new Thickness(16, 6, 16, 6),
            Margin = new Thickness(0, 0, 12, 0),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        approveBtn.SetResourceReference(Button.BackgroundProperty, "BrushAccentPrimary");
        approveBtn.SetResourceReference(Button.ForegroundProperty, "BrushButtonTextOnAccent");
        approveBtn.SetResourceReference(Button.BorderBrushProperty, "BrushAccentPrimary");

        approveBtn.Click += (_, _) => RaiseApprovalRequested();
        buttonPanel.Children.Add(approveBtn);

        stack.Children.Add(buttonPanel);
        border.Child = stack;
        return border;
    }

    private Border BuildTamperedView()
    {
        var border = new Border
        {
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(24),
            Padding = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 640
        };
        border.SetResourceReference(Border.BackgroundProperty, "BrushSurface");
        border.SetResourceReference(Border.BorderBrushProperty, "BrushAccentDanger");

        var stack = new StackPanel { Orientation = Orientation.Vertical };

        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var pip = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        pip.SetResourceReference(Border.BackgroundProperty, "BrushAccentDanger");

        var titleText = new TextBlock
        {
            Text = $"INTEGRITY ALERT // TAMPERED BINARY DETECTED",
            FontSize = 14,
            FontWeight = FontWeights.Bold
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentDanger");
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");

        headerPanel.Children.Add(pip);
        headerPanel.Children.Add(titleText);
        stack.Children.Add(headerPanel);

        var idText = new TextBlock
        {
            Text = $"ID: {Id}   |   FILE: {System.IO.Path.GetFileName(AssemblyPath ?? "")}",
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 16)
        };
        idText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextTertiary");
        idText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyCode");
        stack.Children.Add(idText);

        var descText = new TextBlock
        {
            Text = "The plugin binary does not match its manifest cryptographic SHA-256 digest. This file may have been modified, corrupted, or replaced by an unauthorized third party. Execution is strictly blocked to protect system security.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        descText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
        descText.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamilyUI");
        stack.Children.Add(descText);

        border.Child = stack;
        return border;
    }

    public void ShutdownSafe()
    {
        if (_inner == null) return;
        try
        {
            _inner.Shutdown();
        }
        catch (Exception ex)
        {
            RecordFault("Shutdown", ex);
        }
    }

    public void Dispose()
    {
        if (_inner == null) return;
        try
        {
            _inner.Dispose();
        }
        catch
        {
        }
    }
}
