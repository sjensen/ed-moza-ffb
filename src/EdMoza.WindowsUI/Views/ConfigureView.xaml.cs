using System.Windows.Controls;

namespace EdMoza.WindowsUI.Views;

public partial class ConfigureView : UserControl
{
    public ConfigureView(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.SaveConfig();
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ResetConfig();
        }
    }

    private void AddEffect_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.AddEffect();
        }
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                DefaultExt = "json",
                Filter = "JSON files (*.json)|*.json",
                FileName = "config_export.json"
            };
            
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var json = System.Text.Json.JsonSerializer.Serialize(vm.Config, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    System.IO.File.WriteAllText(dialog.FileName, json);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to export config: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
}
