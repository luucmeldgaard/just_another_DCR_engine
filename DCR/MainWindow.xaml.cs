using DCR.Server;
using DCR.ViewModels;
using System.Windows;

namespace DCR
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            // The DCR program runs inside the app: the graphs, and the HTTP API that events
            // from outside (Siddhi) arrive on. The window shows the same graphs from the root.
            DcrProgram program = DcrProgram.Start(new DispatcherGate(Dispatcher));

            DataContext = new MainViewModel(program.Runtime)
            {
                StatusMessage = program.StartError is null
                    ? $"Listening for events on {program.Url}/events"
                    : $"Not listening for events from outside: {program.StartError}"
            };
        }
    }
}