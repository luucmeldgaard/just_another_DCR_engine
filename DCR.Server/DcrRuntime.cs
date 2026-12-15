using System.Text.Encodings.Web;
using System.Text.Json;
using DCR.Core;
using DCR.Core.Components;
using Activity = DCR.Core.Components.Activity;

namespace DCR.Server
{
    public sealed record EventState(string Name, string? Role, bool Enabled, bool Pending, bool Executed, string TimeLeft);

    public sealed record GraphRef(string GraphId, string Name);

    public sealed record GraphState(
        string GraphId,
        string Name,
        string Process,
        string Key,
        string Info,
        string? ParentId,
        bool Accepting,
        bool HasOverdue,
        IReadOnlyList<EventState> Events,
        IReadOnlyList<GraphRef> Children,
        IReadOnlyDictionary<string, string> Data);

    public sealed record TreeView(string GraphId, string Name, bool Accepting, IReadOnlyList<TreeView> Children);

    /* What the program tells the outside world (Siddhi) when something happened in a graph.
     *   Status  "executed"  the activity was executed, by an event from outside or by a click in the UI
     *           "rejected"  an event from outside was not allowed. Error says why.
     *           "closed"    the graph has left the program: it finished, or it was removed in the UI
     *           "started"   the program has just started and runs no graphs (no process, key or graph)
     *
     *   RequestId  the request id of the event from outside that caused this, if it had one.
     *              The sender uses it to match the answer with what it asked for.
     *   Parent     the name of the graph this graph hangs under, or "" when it hangs under the root.
     *   Data       what is known about the case, as the text of a JSON object: {"customer":"Anna", ...}
     */
    public sealed record ProcessEvent(
        string Process,
        string Key,
        string GraphId,
        string Graph,
        string Activity,
        string Role,
        string Status,
        string Error,
        string RequestId,
        string Timestamp,
        string Parent = "",
        string Data = "");

    /* An event from outside.
     *   Process, Key, Activity  what happened, e.g. "shop", "main", "Receive order"
     *   GraphId    optional. The event is for exactly this graph. If that graph is closed the event
     *              is rejected, so a late answer can never end up in a newer graph for the same key.
     *   RequestId  optional. Sent back with the result (see ProcessEvent).
     *   Message    optional. Something a person should know, e.g. who ordered what.
     *              It is shown in the UI and kept in the journal.
     *   Data       optional. What the sender knows about the case, as keys and values of text.
     *              It is added to what the graph already has, see DcrRuntime.
     */
    public sealed record IncomingEvent(string? Process, string? Key, string? Activity, string? GraphId, string? RequestId, string? Message,
        IReadOnlyDictionary<string, string>? Data = null);

    // One line in the journal of what has happened in the program.
    public sealed record JournalEntry(DateTime Time, string Graph, string Text);

    // The answer to an event from outside.
    public sealed record EventOutcome(bool Success, string Message, string? GraphId, bool Started);

    // The answer to executing an activity in a graph by its id.
    public sealed record ExecuteOutcome(bool GraphFound, bool Success, string Message, IReadOnlyList<string> EnabledEvents);

    /* The running DCR program: every graph that is running right now, and the
     * rules for what an event from outside means.
     *
     * All graphs hang in one tree, connected through the engine's TreeNode:
     *
     *   DCR PROGRAM            the root. It has no rules of its own.
     *   └── SHOP MAIN          the flower shop (process "shop", key "main")
     *       ├── ORDER-3f2a     orders the shop created itself, one per order it received
     *       └── ORDER-91cc     (process "order", key "91cc")
     *
     * The UI shows the same tree, starting at the root, so it sees every graph
     * no matter if it was started by a click or by an event from outside.
     *
     * Where a graph hangs in the tree and what it is to the outside world are two things.
     * ORDER-3f2a above belongs to the shop: the shop is not accepting until the order is.
     * But to the outside world it is a graph of its own: the process "order" with the key "3f2a",
     * found by that process and key, and announced under it.
     *
     * An event from outside names a process, a key and an activity. The program
     * decides what that means: start a new graph for the key, execute the
     * activity in the graph that is already running for it, or reject it.
     *
     * Every executed activity is announced through Published, also the ones the
     * UI executes directly in the engine. That is how Siddhi hears about them.
     *
     * The program also keeps a journal of what has happened, and for every graph
     * the latest message that came with an event from outside. The UI shows both.
     *
     * Every graph also has data: a small dictionary of keys and values, all text, with what is
     * known about the case (who ordered, which flowers). An event from outside can
     * bring data, which is added to what the graph has. A graph that another graph creates starts
     * with a copy of that graph's data (an order knows what the shop knew when it was created). And everything a graph does is announced with its data, so
     * Siddhi can pass it on to whoever needs it. The data lives next to the graph, here in the
     * program: the engine has no data, and no rule can look at it.
     *
     * Nothing here changes the engine. Graphs are only used through DCR_Engine's
     * public methods, and every use goes through the gate (see EngineGate.cs).
     */
    public sealed class DcrRuntime
    {
        private sealed class Instance(string process, string key, DCR_Engine graph)
        {
            public string Process { get; } = process;
            public string Key { get; } = key;
            public DCR_Engine Graph { get; } = graph;
            public string Info { get; set; } = "";   // the latest message from outside about this graph
            public Dictionary<string, string> Data { get; } = new();   // what is known about the case
        }

        private const int JournalSize = 300;

        private readonly IEngineGate gate;
        private readonly DCR_Engine root;
        private readonly List<Instance> instances = new();              // every graph that is an instance of a process, wherever it hangs
        private readonly Dictionary<Guid, Instance> ownerOf = new();    // every graph we listen to -> the instance it is part of
        private readonly List<JournalEntry> journal = new();
        private string latestInfo = "";

        // Set while an event from outside is being handled, so OnExecuted knows what caused the activity.
        private IncomingEvent? handling;

        // Raised inside the gate, so handlers must be quick and must not block.
        public event Action<ProcessEvent>? Published;

        public TreeNode Root => root.node;

        public DcrRuntime(IEngineGate gate)
        {
            this.gate = gate;
            this.root = new DCR_Engine("DCR PROGRAM");

            // Every graph that is not created by another graph can be started by hand: it gets a button on the root.
            foreach (ProcessDefinition definition in ProcessDefinitions.All.Where(d => !d.CreatedByGraph))
            {
                root.AddActivity($"Start {definition.Name}", (graph, id) =>
                {
                    StartInstance(definition, NextFreeKey(definition));
                    return new ActivityResult(true);
                }, role: "operator");
            }

            root.Start();

            // A graph can create sub-graphs (the shop creates an order for every order it receives).
            DCR_Builder.GraphSpawned += OnSpawned;
        }

        // --- events from outside ---

        public EventOutcome HandleEvent(IncomingEvent incoming)
        {
            return gate.Run(() =>
            {
                string process = incoming.Process ?? "";
                string key = incoming.Key ?? "";
                string activity = incoming.Activity ?? "";

                handling = incoming;
                try
                {
                    Instance? instance;
                    bool started = false;

                    if (!string.IsNullOrEmpty(incoming.GraphId))
                    {
                        // The event is for one exact graph, typically the answer to something that graph asked for.
                        DCR_Engine? target = Find(incoming.GraphId);
                        instance = target is null ? null : ownerOf.GetValueOrDefault(target.Id);
                        if (target is null || instance is null)
                        {
                            return Reject(process, key, null, activity, "The graph the event is for is closed");
                        }

                        (bool ok, string why) = ExecuteWithData(instance, target, activity, incoming.Data);
                        return ok
                            ? new EventOutcome(true, "", target.Id.ToString(), false)
                            : Reject(instance.Process, instance.Key, target, activity, why);
                    }

                    ProcessDefinition? definition = ProcessDefinitions.Find(process);
                    if (definition is null)
                    {
                        return Reject(process, key, null, activity, $"Unknown process '{process}'");
                    }

                    instance = FindInstance(definition.Name, key);
                    if (instance is null)
                    {
                        if (definition.CreatedByGraph || activity != definition.StartActivity)
                        {
                            string how = definition.CreatedByGraph ? "It is created by another graph."
                                : definition.StartActivity is null ? "It can only be started by hand."
                                : $"It is started by '{definition.StartActivity}'.";
                            return Reject(process, key, null, activity, $"No {process} graph is running for '{key}'. {how}");
                        }
                        instance = StartInstance(definition, key);
                        started = true;
                    }

                    (bool success, string message) = ExecuteWithData(instance, instance.Graph, activity, incoming.Data);
                    if (!success)
                    {
                        return Reject(process, key, instance.Graph, activity, message) with { Started = started };
                    }
                    return new EventOutcome(true, "", instance.Graph.Id.ToString(), started);
                }
                finally
                {
                    handling = null;
                }
            });
        }

        // --- used by the UI ---

        // Changes whenever a line is added to the journal.
        public int JournalVersion { get; private set; }

        // The journal, oldest first.
        public IReadOnlyList<JournalEntry> Journal()
        {
            return gate.Run(() => journal.ToList());
        }

        // The latest message from outside about the graph the node is part of. For the root: the latest of all.
        public string InfoFor(TreeNode node)
        {
            return gate.Run(() =>
            {
                for (TreeNode? at = node; at is not null; at = at.GetParent())
                {
                    Instance? instance = instances.FirstOrDefault(i => i.Graph.node == at);
                    if (instance is not null) return instance.Info;
                }
                return latestInfo;
            });
        }

        // --- used by the API to look at and control single graphs ---

        // Starts a graph by hand. If one is already running for the key, that one is returned.
        public GraphState? Start(string? process, string? key)
        {
            return gate.Run(() =>
            {
                ProcessDefinition? definition = ProcessDefinitions.Find(process);
                if (definition is null) return null;

                Instance? running = FindInstance(definition.Name, key ?? "");
                if (running is null && definition.CreatedByGraph) return null;   // only another graph can create it
                Instance instance = running ?? StartInstance(definition, key ?? "");
                return Describe(instance.Graph);
            });
        }

        public TreeView Tree()
        {
            return gate.Run(() => DescribeTree(root.node));
        }

        public GraphState? Snapshot(string graphId)
        {
            return gate.Run(() =>
            {
                DCR_Engine? graph = Find(graphId);
                return graph is null ? null : Describe(graph);
            });
        }

        public ExecuteOutcome ExecuteInGraph(string graphId, string activity)
        {
            return gate.Run(() =>
            {
                DCR_Engine? graph = Find(graphId);
                if (graph is null) return new ExecuteOutcome(false, false, $"Unknown graph '{graphId}'", []);

                handling = new IncomingEvent(null, null, activity, graphId, null, null);
                bool success;
                string message;
                try
                {
                    (success, message) = Execute(graph, activity);
                    if (!success)
                    {
                        Instance? owner = ownerOf.GetValueOrDefault(graph.Id);
                        Reject(owner?.Process ?? "", owner?.Key ?? "", graph, activity, message);
                    }
                }
                finally
                {
                    handling = null;
                }

                // The graph may have finished and left the tree because of the activity.
                DCR_Engine? after = Find(graphId);
                return new ExecuteOutcome(true, success, message, after is null ? [] : EnabledNames(after));
            });
        }

        // Same as pressing 'Accept violation(s)' in the UI.
        public GraphState? AcceptViolations(string graphId)
        {
            return gate.Run(() =>
            {
                DCR_Engine? graph = Find(graphId);
                if (graph is null) return null;
                graph.ViolationsOverride();
                return Describe(graph);
            });
        }

        // Notices graphs that left the tree without an activity being executed, e.g. "Remove graph"
        // in the UI, which works directly on the tree. The program calls this once a second.
        public void Sweep()
        {
            gate.Run(() =>
            {
                Forget();
                return true;
            });
        }

        // Tells the outside world that the program has just started, so it runs no graphs.
        public void AnnounceStarted()
        {
            gate.Run(() =>
            {
                Published?.Invoke(new ProcessEvent("", "", "", "", "", "", "started", "", "", Now()));
                return true;
            });
        }

        // --- everything below must be called inside the gate ---

        private Instance StartInstance(ProcessDefinition definition, string key)
        {
            Func<string, DCR_Engine> build = definition.Build
                ?? throw new InvalidOperationException($"A {definition.Name} graph is only created by another graph.");
            var instance = new Instance(definition.Name, key, build(key));
            root.node.AddChild(instance.Graph.node);
            instances.Add(instance);
            Note(instance.Graph.name, "Started");
            Watch();
            return instance;
        }

        /* A graph in the tree has created a sub-graph and says what it is: an instance of a process,
         * with a key. It stays where it hangs, under the graph that created it, but from here on it
         * is an instance of its own, so events find it by process and key, and what it does is
         * announced under its own process and key.
         *
         * It is started the same way as a graph that an event starts: its start activity is executed.
         * That is announced like everything else, which is how Siddhi learns that the graph exists.
         *
         * Called from inside the activity that creates the graph, so already inside the gate.
         */
        private void OnSpawned(DCR_Engine graph, string process, string key)
        {
            if (!InTree(graph.node)) return;   // not a graph of this program

            string parent = graph.node.GetParent()?.graph.name ?? "";
            var instance = new Instance(process, key, graph)
            {
                Info = $"{DateTime.Now:HH:mm:ss}  Started by {parent}"
            };
            // It starts with a copy of what the graph that created it knows.
            if (graph.node.GetParent() is TreeNode creator && ownerOf.GetValueOrDefault(creator.GetId()) is Instance from)
            {
                foreach ((string name, string value) in from.Data)
                {
                    instance.Data[name] = value;
                }
            }
            instances.Add(instance);
            Note(graph.name, $"Started by {parent}");
            Watch();

            string? startActivity = ProcessDefinitions.Find(process)?.StartActivity;
            if (startActivity is null) return;

            // The start activity is not caused by the event from outside that is being handled now.
            IncomingEvent? outer = handling;
            handling = null;
            try
            {
                Execute(graph, startActivity);
            }
            finally
            {
                handling = outer;
            }
        }

        // Is the graph still in the program's tree? A finished graph has left it, and its sub-graphs with it.
        private bool InTree(TreeNode node)
        {
            TreeNode top = node;
            while (top.GetParent() is TreeNode parent)
            {
                top = parent;
            }
            return top == root.node;
        }

        private Instance? FindInstance(string process, string key)
        {
            Forget();
            return instances.FirstOrDefault(i => i.Process == process && i.Key == key);
        }

        private string NextFreeKey(ProcessDefinition definition)
        {
            Forget();
            for (int number = 1; ; number++)
            {
                string key = number == 1 ? "" : number.ToString();
                if (!instances.Any(i => i.Process == definition.Name && i.Key == key)) return key;
            }
        }

        // The data an event brings is added before the activity is executed, so what is announced
        // about the activity already has it. If the graph does not allow the activity, the data is not kept.
        private (bool success, string message) ExecuteWithData(
            Instance instance, DCR_Engine graph, string activityName, IReadOnlyDictionary<string, string>? data)
        {
            if (data is null || data.Count == 0) return Execute(graph, activityName);

            var before = new Dictionary<string, string>(instance.Data);
            foreach ((string key, string value) in data)
            {
                instance.Data[key] = value;
            }

            (bool success, string message) = Execute(graph, activityName);
            if (!success)
            {
                instance.Data.Clear();
                foreach ((string key, string value) in before)
                {
                    instance.Data[key] = value;
                }
            }
            return (success, message);
        }

        private static readonly JsonSerializerOptions DataJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static string DataText(Instance? instance)
        {
            return instance is null ? "" : JsonSerializer.Serialize(instance.Data, DataJson);
        }

        private (bool success, string message) Execute(DCR_Engine graph, string activityName)
        {
            Activity? activity = graph.GetAllIncludedActivities().FirstOrDefault(a => a.Name == activityName);
            if (activity is null)
            {
                return (false, $"'{activityName}' is not included in {graph.name} right now (it is excluded or does not exist)");
            }

            // When it succeeds, the graph raises ActivityExecuted, and OnExecuted announces it.
            ActivityResult result = graph.Execute(activity);
            return (result.Success, result.Error ?? "");
        }

        // Listens to every graph in the tree, also the ones that graphs spawn themselves.
        private void Watch()
        {
            foreach (Instance instance in instances)
            {
                WatchTree(instance.Graph.node, instance);
            }
        }

        private void WatchTree(TreeNode node, Instance owner)
        {
            if (!ownerOf.ContainsKey(node.GetId()))
            {
                DCR_Engine graph = node.graph;
                graph.ActivityExecuted += activity => OnExecuted(graph, activity);
            }
            ownerOf[node.GetId()] = owner;

            foreach (TreeNode child in node.GetChildren())
            {
                // A sub-graph that is an instance of its own is not part of the instance above it.
                WatchTree(child, instances.FirstOrDefault(i => i.Graph.node == child) ?? owner);
            }
        }

        private void OnExecuted(DCR_Engine graph, Activity activity)
        {
            Watch(); // the activity may have spawned a new graph

            Instance? owner = ownerOf.GetValueOrDefault(graph.Id);
            string message = handling?.Message ?? "";
            if (owner is not null && message != "")
            {
                owner.Info = $"{DateTime.Now:HH:mm:ss}  {message}";
                latestInfo = $"{owner.Info}  ({graph.name})";
            }
            Note(graph.name, activity.Name
                + (handling is null ? "" : " (event from outside)")
                + (message == "" ? "" : $": {message}"));

            TreeNode? above = graph.node.GetParent();
            string parent = above is null || above == root.node ? "" : above.graph.name;

            Published?.Invoke(new ProcessEvent(
                owner?.Process ?? "", owner?.Key ?? "", graph.Id.ToString(), graph.name,
                activity.Name, activity.Role ?? "", "executed", "", handling?.RequestId ?? "", Now(), parent, DataText(owner)));

            Forget(); // the activity may have finished the graph
        }

        // Graphs remove themselves from the tree when they are finished, and the UI can remove them too.
        // A graph that leaves takes its sub-graphs along. Either way the outside world is told that
        // each of them is closed, so it does not wait for it.
        private void Forget()
        {
            List<Instance> gone = instances.Where(i => !InTree(i.Graph.node)).ToList();
            foreach (Instance instance in gone)
            {
                Note(instance.Graph.name, "Closed");
                Published?.Invoke(new ProcessEvent(
                    instance.Process, instance.Key, instance.Graph.Id.ToString(), instance.Graph.name,
                    "", "", "closed", "", "", Now()));

                instances.Remove(instance);
                foreach (Guid graphId in ownerOf.Where(pair => pair.Value == instance).Select(pair => pair.Key).ToList())
                {
                    ownerOf.Remove(graphId);
                }
            }
        }

        private EventOutcome Reject(string process, string key, DCR_Engine? graph, string activity, string message)
        {
            Note(graph?.name ?? $"{process} {key}".Trim(), $"Rejected '{activity}': {message}");
            Published?.Invoke(new ProcessEvent(
                process, key, graph?.Id.ToString() ?? "", graph?.name ?? "",
                activity, "", "rejected", message, handling?.RequestId ?? "", Now()));
            return new EventOutcome(false, message, graph?.Id.ToString(), false);
        }

        private void Note(string graph, string text)
        {
            journal.Add(new JournalEntry(DateTime.Now, graph, text));
            if (journal.Count > JournalSize) journal.RemoveAt(0);
            JournalVersion++;
        }

        private static string Now()
        {
            return DateTime.UtcNow.ToString("o");
        }

        private DCR_Engine? Find(string graphId)
        {
            return Guid.TryParse(graphId, out Guid id) ? root.node.FindGraph(id) : null;
        }

        private static List<string> EnabledNames(DCR_Engine graph)
        {
            return graph.GetAllIncludedActivities()
                .Where(a => graph.IsPossibleAction(a.Id))
                .Select(a => a.Name)
                .ToList();
        }

        private GraphState Describe(DCR_Engine graph)
        {
            // Enabled is read first: checking it is what starts the timer on timed conditions.
            List<EventState> events = graph.GetAllIncludedActivities()
                .Select(a => new EventState(
                    a.Name,
                    a.Role,
                    graph.IsPossibleAction(a.Id),
                    graph.IsPending(a.Id),
                    graph.IsExecuted(a.Id),
                    DCR_Engine.FormatTimeLeft(graph, a).Trim()))
                .ToList();

            List<GraphRef> children = graph.node.GetChildren()
                .Select(child => new GraphRef(child.GetId().ToString(), child.graph.name))
                .ToList();

            Instance? owner = ownerOf.GetValueOrDefault(graph.Id);
            return new GraphState(
                graph.Id.ToString(),
                graph.name,
                owner?.Process ?? "",
                owner?.Key ?? "",
                owner?.Info ?? "",
                graph.node.GetParent()?.GetId().ToString(),
                graph.IsAcceptingState(),
                graph.HasOverdue(),
                events,
                children,
                owner is null ? new Dictionary<string, string>() : new Dictionary<string, string>(owner.Data));
        }

        private static TreeView DescribeTree(TreeNode node)
        {
            return new TreeView(
                node.GetId().ToString(),
                node.graph.name,
                node.graph.IsAcceptingState(),
                node.GetChildren().Select(DescribeTree).ToList());
        }
    }
}
