using System.Windows;
using System.Windows.Data;

namespace EdMoza.WindowsUI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        
        // Recovery supervisor armed for production (t_be6c148d): re-attempt the
        // MOZA base-open + router re-attach on a slow cadence while the engine runs
        // but the write path is off, so a transiently-unavailable base recovers.
        // uiDispatch marshals the recovery-supervisor/ErrorHandler UI updates onto
        // the WPF UI thread — no background ObservableCollection/status mutation
        // racing the UI (the fea5737 rig-crash class).
        var viewModel = new MainViewModel(
            writeRecoveryInterval: System.TimeSpan.FromMilliseconds(2500),
            uiDispatch: a =>
            {
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is null || d.CheckAccess()) a();
                else d.BeginInvoke(a);
            });
        DataContext = viewModel;

        // Bind ViewState converter
        var converter = new ViewStateConverter();
        this.Resources["ViewStateConverter"] = converter;
        
        // Set up views
        var configView = new ConfigureView(viewModel);
        var diagView = new DiagnosticsView();
        
        viewModel.SetView(configView, diagView);
    }

    private void ViewConfigure_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.SwitchView(ViewState.Configure);
    }

    private void ViewDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.SwitchView(ViewState.Diagnostics);
    }
}

public class ViewStateConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (values.Length >= 2 && values[0] is ViewState currentView && values[1] is ViewState targetView)
        {
            return parameter is not null ? currentView == targetView : currentView == ViewState.Configure;
        }
        return false;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
