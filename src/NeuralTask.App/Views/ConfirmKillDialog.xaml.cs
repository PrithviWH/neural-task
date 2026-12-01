using System.Windows;
using System.Windows.Input;
using NeuralTask.Core.Models;

namespace NeuralTask.App.Views;

public partial class ConfirmKillDialog : Window
{
    public bool IsConfirmed { get; private set; }

    public ConfirmKillDialog(ProcessIdentity target)
    {
        InitializeComponent();

        TextProcessName.Text = string.IsNullOrEmpty(target.ProcessName) ? $"PID {target.Pid}" : target.ProcessName;
        TextPid.Text = $"PID: {target.Pid}";
        TextExecutablePath.Text = string.IsNullOrEmpty(target.ExecutablePath) ? "Executable path unavailable" : target.ExecutablePath;

        DialogHeaderBar.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };
    }

    public ConfirmKillDialog(ProcessSnapshot target)
        : this(target.ToIdentity())
    {
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        IsConfirmed = true;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        IsConfirmed = false;
        DialogResult = false;
        Close();
    }
}
