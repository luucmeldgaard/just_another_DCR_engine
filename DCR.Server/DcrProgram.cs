using System.Text.Json;

namespace DCR.Server
{
    /* The DCR program without its window: the running graphs, the HTTP API that
     * events arrive on, and the link back to Siddhi.
     *
     * It is started in two ways, with the same result for the outside world:
     *
     *   Program.cs (this project)   without a UI, in a console or in Docker
     *   the WPF app (DCR)     with the window on top of the same graphs
     *
     * HTTP API:
     *
     *   POST /events                                an event from outside: {"process", "key", "activity"}
     *                                               and optionally "graph_id", "request_id", "message" and "data"
     *   GET  /log                                   what has happened in the program
     *   GET  /definitions                           the processes that can be started
     *   GET  /graphs                                the tree of running graphs
     *   POST /graphs?definition=...&key=...         start a graph by hand
     *   GET  /graphs/{graphId}                      state of one graph, with its parent and children
     *   POST /graphs/{graphId}/events/{activity}    execute an activity in one graph
     *   POST /graphs/{graphId}/violations/accept    accept overdue deadlines
     *   GET  /health
     */
    public sealed class DcrProgram
    {
        public const string DefaultUrl = "http://localhost:5020";
        public const string DefaultSiddhiUrl = "http://localhost:7172/dcr";

        private readonly WebApplication app;
        private Timer? sweepTimer; // once a second: notice graphs that were removed from the tree

        public DcrRuntime Runtime { get; }
        public string Url { get; }
        public string SiddhiUrl { get; }

        // Null when the API is listening. Otherwise why it is not, e.g. the port is in use.
        public string? StartError { get; private set; }

        private DcrProgram(IEngineGate gate, string url, string siddhiUrl)
        {
            Url = url;
            SiddhiUrl = siddhiUrl;
            Runtime = new DcrRuntime(gate);

            var publisher = new SiddhiPublisher(siddhiUrl);
            Runtime.Published += publisher.Publish;

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            app = builder.Build();
            app.Urls.Clear(); // only listen where we say, not on a URL from launchSettings.json
            app.Urls.Add(url);
            MapEndpoints(app, Runtime);
        }

        /* Starts the program and its API.
         *   DCR_API_URL      where the API listens (default http://localhost:5020, in Docker http://0.0.0.0:8080)
         *   SIDDHI_DCR_URL   where executed and rejected activities are sent (default http://localhost:7172/dcr)
         */
        public static DcrProgram Start(IEngineGate gate)
        {
            bool inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
            string url = Setting("DCR_API_URL", inContainer ? "http://0.0.0.0:8080" : DefaultUrl);
            string siddhiUrl = Setting("SIDDHI_DCR_URL", DefaultSiddhiUrl);

            var program = new DcrProgram(gate, url, siddhiUrl);
            try
            {
                // Started on another thread, so it also works when the caller is a UI thread.
                Task.Run(() => program.app.StartAsync()).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
                // Typically the port is in use: the program is already running somewhere else.
                // Then that one talks to Siddhi, and this one must not tell Siddhi anything.
                program.StartError = error.Message;
                return program;
            }

            program.Runtime.AnnounceStarted();
            program.sweepTimer = new Timer(_ => program.Sweep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            return program;
        }

        private void Sweep()
        {
            try
            {
                Runtime.Sweep();
            }
            catch (Exception)
            {
                // The UI thread is gone because the app is closing. There is nothing left to notice.
                sweepTimer?.Dispose();
            }
        }

        public void WaitForShutdown()
        {
            app.WaitForShutdown();
        }

        private static string Setting(string name, string fallback)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? fallback : value.TrimEnd('/');
        }

        private static void MapEndpoints(WebApplication app, DcrRuntime runtime)
        {
            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

            app.MapGet("/definitions", () => Results.Ok(new
            {
                definitions = ProcessDefinitions.All.Select(d => new { name = d.Name, startActivity = d.StartActivity }),
            }));

            // An event from outside, typically from Siddhi. Siddhi's JSON sink wraps the
            // event as {"event": {...}}, a plain {...} is accepted too.
            app.MapPost("/events", (JsonElement body) =>
            {
                JsonElement fields = body.ValueKind == JsonValueKind.Object
                    && body.TryGetProperty("event", out JsonElement wrapped)
                    && wrapped.ValueKind == JsonValueKind.Object ? wrapped : body;

                EventOutcome outcome = runtime.HandleEvent(new IncomingEvent(
                    Text(fields, "process"), Text(fields, "key"), Text(fields, "activity"),
                    Text(fields, "graph_id"), Text(fields, "request_id"), Text(fields, "message"), Data(fields)));
                var answer = new
                {
                    error = !outcome.Success,
                    message = outcome.Message,
                    graphId = outcome.GraphId,
                    started = outcome.Started,
                };
                // 409: the event was understood, but the graphs do not allow it right now.
                return outcome.Success ? Results.Ok(answer) : Results.Conflict(answer);
            });

            app.MapGet("/graphs", () => Results.Ok(runtime.Tree()));

            // What has happened in the program, oldest first. The UI shows the same.
            app.MapGet("/log", () => Results.Ok(runtime.Journal().Select(entry => new
            {
                time = entry.Time.ToString("HH:mm:ss"),
                graph = entry.Graph,
                text = entry.Text,
            })));

            app.MapPost("/graphs", (string? definition, string? key) =>
            {
                GraphState? state = runtime.Start(definition, key);
                return state is null
                    ? Results.NotFound(new { error = true, message = $"Unknown definition '{definition}'" })
                    : Results.Ok(state);
            });

            app.MapGet("/graphs/{graphId}", (string graphId) =>
            {
                GraphState? state = runtime.Snapshot(graphId);
                return state is null ? UnknownGraph(graphId) : Results.Ok(state);
            });

            app.MapPost("/graphs/{graphId}/events/{activity}", (string graphId, string activity) =>
            {
                ExecuteOutcome outcome = runtime.ExecuteInGraph(graphId, activity);
                if (!outcome.GraphFound) return UnknownGraph(graphId);

                var answer = new { error = !outcome.Success, message = outcome.Message, enabledEvents = outcome.EnabledEvents };
                return outcome.Success ? Results.Ok(answer) : Results.Conflict(answer);
            });

            app.MapPost("/graphs/{graphId}/violations/accept", (string graphId) =>
            {
                GraphState? state = runtime.AcceptViolations(graphId);
                return state is null ? UnknownGraph(graphId) : Results.Ok(state);
            });
        }

        private static string? Text(JsonElement fields, string name)
        {
            return fields.ValueKind == JsonValueKind.Object
                && fields.TryGetProperty(name, out JsonElement value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        /* The data of an event: keys and values of text. It is accepted as a JSON object,
         *   "data": {"customer": "Anna", "flowers": "roses"}
         * or as a text with a JSON object in it, which is how Siddhi sends it (a stream in Siddhi
         * has fixed attributes, so the dictionary travels through it as one text):
         *   "data": "{\"customer\":\"Anna\",\"flowers\":\"roses\"}"
         * A value that is not text is kept as it is written. Anything else is left out.
         */
        private static Dictionary<string, string>? Data(JsonElement fields)
        {
            if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty("data", out JsonElement data)) return null;

            if (data.ValueKind == JsonValueKind.String)
            {
                string text = data.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(text)) return null;
                try
                {
                    using JsonDocument parsed = JsonDocument.Parse(text);
                    return Pairs(parsed.RootElement);
                }
                catch (JsonException)
                {
                    return null;
                }
            }
            return Pairs(data);
        }

        private static Dictionary<string, string>? Pairs(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) return null;

            var pairs = new Dictionary<string, string>();
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Null) continue;
                pairs[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? ""
                    : property.Value.GetRawText();
            }
            return pairs;
        }

        // 404: the graph never existed, or it is finished and has left the tree.
        private static IResult UnknownGraph(string graphId)
        {
            return Results.NotFound(new { error = true, message = $"Unknown graph '{graphId}'" });
        }
    }
}
