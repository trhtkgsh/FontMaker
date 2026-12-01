using System.Windows;
using FontMaker.Services;
using FontMaker.ViewModels;

namespace FontMaker;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        Editor.PointerPressed += _viewModel.OnPointerPressed;
        Editor.PointerMoved += _viewModel.OnPointerMoved;
        Editor.PointerReleased += _viewModel.OnPointerReleased;

        if (Environment.GetCommandLineArgs().Contains("--api", StringComparer.OrdinalIgnoreCase))
        {
            var api = new FontApiServer(_viewModel, Dispatcher);
            api.Start();
            Closed += (_, _) => api.Dispose();
        }
    }
}
