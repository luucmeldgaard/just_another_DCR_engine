using DCR.MVVM;

namespace DCR.ViewModels
{
    public class ActivityViewModel
    {
        public string Name { get; }
        public bool IsEnabled { get; }
        public RelayCommand CreateChildActivityCommand { get; }

        // Who is meant to execute the activity, e.g. "florist" or "courier". Two roles mean that a
        // system executes it, not a person: "cep" (Siddhi) and "bpmn" (a BPMN process).
        public string? Role { get; }

        // The button text shows who executes the activity, so a user can see which buttons are theirs.
        public string Label => Role switch
        {
            "cep" => $"{Name} (CEP, automatic)",
            "bpmn" => $"{Name} (BPMN, automatic)",
            null or "" => Name,
            _ => $"{Name} ({Role})"
        };

        public ActivityViewModel(string name, string? role, Action execute, bool isEnabled)
        {
            Name = name;
            Role = role;
            IsEnabled = isEnabled;
            CreateChildActivityCommand = new RelayCommand(execute);
        }
    }
}
