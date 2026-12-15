using DCR.Core;
using DCR.Core.Components;
using DCR.MVVM;
using DCR.Server;
using System.Data;
using System.Windows;
using System.Windows.Threading;

namespace DCR.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        private readonly DispatcherTimer _deadineTimer = new();
        public string CurrentName => _currentNode.graph.name;
        public int PossibleCount => _currentNode.graph.GetPossibleActivities().Count;
        public List<ActivityViewModel> Activities { get; private set; } = new();
        public string ChildrenButtonText => $"({_currentNode.GetChildren().Count}) Graphs";
        public RelayCommand OpenChildrenCommand { get; }
        public string ParentButtonText => $"Go back to: {_currentNode.GetParent()?.graph.name ?? ""}";
        public bool HasParent => _currentNode.GetParent() is not null;
        public bool HasViolation => (_currentNode.graph.HasViolations());
        public RelayCommand GoToParentCommand { get; }
        public RelayCommand UpdateCommand { get; }
        public RelayCommand AcceptViolationsCommand { get; }
        public RelayCommand RemoveGraphCommand { get; }
        private string _statusMessage = "";
        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                _statusMessage = value;
                OnPropertyChanged();
            }
        }

        private TreeNode _currentNode;
        public TreeNode CurrentNode
        {
            get => _currentNode;
            set
            {
                _currentNode = value;
                RefreshView();
            }
        }


        // The top of the tree of running graphs. The graphs are owned by the DCR program
        // (DcrRuntime), which also starts and executes them when an event arrives from outside.
        private readonly TreeNode _root;
        private readonly DcrRuntime _runtime;

        // The latest message that came with an event from outside about the graph we are looking at,
        // e.g. who ordered what. Empty when there is none.
        public string InfoText => _runtime.InfoFor(_currentNode);
        public bool HasInfo => InfoText != "";

        // What has happened in the program, newest first.
        public List<string> LogLines { get; private set; } = new();
        private int _shownJournalVersion = -1;

        public MainViewModel(DcrRuntime runtime)
        {
            _runtime = runtime;
            _root = runtime.Root;
            _currentNode = _root;

            OpenChildrenCommand = new RelayCommand(OpenChildren);
            GoToParentCommand = new RelayCommand(GoToParent);
            UpdateCommand = new RelayCommand(() => RefreshView());
            AcceptViolationsCommand = new RelayCommand(AcceptViolations);
            RemoveGraphCommand = new RelayCommand(RemoveGraph);

            _deadineTimer.Tick += (sender, e) =>
            {
                RefreshView();
            };

            RefreshView();
        }

        private void ExecuteActivity(Activity activity)
        {
            ActivityResult result = _currentNode.graph.Execute(activity);
            StatusMessage = result.Success ? $"Udført: {activity.Name}" : $"Fejl: {result.Error}";

            RefreshView();
        }

        private void RefreshView()
        {
            // The graph we are looking at can be finished or removed by an event from outside.
            // Then it is no longer part of the tree, and we go back to the top.
            if (!IsInTree(_currentNode))
            {
                StatusMessage = $"{_currentNode.graph.name} is finished.";
                _currentNode = _root;
            }

            Activities =_currentNode.graph.GetAllIncludedActivities()
                .Select(activity => new ActivityViewModel(activity.Name, activity.Role, () => ExecuteActivity(activity), _currentNode.graph.IsPossibleAction(activity.Id)))
                .ToList();

            OnPropertyChanged(nameof(Activities));
            OnPropertyChanged(nameof(PossibleCount));
            OnPropertyChanged(nameof(ChildrenButtonText));
            OnPropertyChanged(nameof(ParentButtonText));
            OnPropertyChanged(nameof(HasParent));
            OnPropertyChanged(nameof(HasViolation));
            OnPropertyChanged(nameof(CurrentName));
            OnPropertyChanged(nameof(InfoText));
            OnPropertyChanged(nameof(HasInfo));

            // The log is only rebuilt when something new has happened, so it does not jump while you read it.
            if (_runtime.JournalVersion != _shownJournalVersion)
            {
                _shownJournalVersion = _runtime.JournalVersion;
                LogLines = _runtime.Journal()
                    .Reverse()
                    .Select(entry => $"{entry.Time:HH:mm:ss}  {entry.Graph}: {entry.Text}")
                    .ToList();
                OnPropertyChanged(nameof(LogLines));
            }

            SchedueleNextDeadline();
        }

        private bool IsInTree(TreeNode node)
        {
            TreeNode top = node;
            while (top.GetParent() is TreeNode parent)
            {
                top = parent;
            }
            return top == _root;
        }

        private void SchedueleNextDeadline()
        {
            _deadineTimer.Interval = TimeSpan.FromSeconds(1);
            _deadineTimer.Start();
        }

        private void OpenChildren()
        {
            var dialog = new SelectChildWindow(_currentNode.GetChildren())
            {
                Owner = Application.Current.MainWindow
            };

            if (dialog.ShowDialog() == true && dialog.SelectedNode != null)
            {
                StatusMessage = $"Valgt: {dialog.SelectedNode.graph.name}";
                CurrentNode = dialog.SelectedNode;
            }
        }

        private void GoToParent()
        {
            TreeNode? parent = _currentNode.GetParent();
            if (parent != null)
            {
                _currentNode = parent;
                RefreshView();
            }
        }

        private void AcceptViolations()
        {
            _currentNode.graph.ViolationsOverride();
            StatusMessage = "Violations accepted. ";
            RefreshView();
        }

        private void RemoveGraph()
        {
            TreeNode? parentNode = _currentNode.GetParent();
            if (parentNode != null)
            {
                TreeNode temp = _currentNode;
                _currentNode = parentNode;
                _currentNode.RemoveChild(temp);
                RefreshView();
            }

        }
    }
}
