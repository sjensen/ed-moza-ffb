using System.Windows.Controls;
using System.Windows;

namespace EdMoza.WindowsUI.Views;

public partial class DiagnosticsView : UserControl
{
    public DiagnosticsView()
    {
        InitializeComponent();
        LoadDiagnostics();
    }

    private void LoadScenario_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            FileName = "scenario.json"
        };
        
        if (dialog.ShowDialog() == true)
        {
            MessageBox.Show($"Loading scenario: {dialog.FileName}", "Diagnostics", 
                          MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RunTest_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show("Running diagnostics test...", "Diagnostics", 
                      MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void LoadDiagnostics()
    {
        // Integration with harness's signal monitor would go here
        // In production, this would call Harness engine APIs to pull live metrics
    }
}
