# DCR

A DCR graph engine in C#, with a desktop app to run graphs by hand, a program that runs them behind an HTTP API, and an example: a flower shop. The program can be connected to [Siddhi](https://siddhi.io) (complex event processing) without changing anything in Siddhi.

DCR graphs (Dynamic Condition Response graphs) are declarative process models: instead of drawing the path through a process, you write the rules between its activities, and everything the rules allow is allowed.

## Projects

| Project | What |
|---|---|
| `DCR.Core` | The engine (`DCR_Engine`, `RuleEngine`, `TreeNode`), and the example graphs in `DCR_Builder` |
| `DCR.Server` | The program: the running graphs, an HTTP API that events arrive on, and the link to Siddhi. Runs without a UI, in a console or in Docker |
| `DCR` | The WPF app. It runs the same program, with a window on top to see the graphs and execute activities by hand |
| `DCR.Tests` | Tests of the engine and the flower shop |
| `examples/siddhi` | A Siddhi app that connects to the flower shop |

`DCR.Core` has no dependencies. The WPF app needs Windows. Everything needs the .NET 10 SDK.

## The engine

A graph has activities and rules. Every activity is included or excluded, pending or not, and executed or not. That is the graph's marking.

| Rule | `A → B` means |
|---|---|
| Condition | B can only be executed when A has been executed (or A is excluded). With a duration: only that long after A was last executed |
| Response | When A is executed, B becomes pending: it has to be executed before the graph is accepting. With a duration: within that time |
| Include | When A is executed, B is included |
| Exclude | When A is executed, B is excluded |
| Milestone | B cannot be executed while A is included and pending |

A graph is accepting when no included activity is pending, and no sub-graph is non-accepting. A pending activity with a deadline that has passed is overdue, and then nothing can be executed until the violation is accepted.

Graphs hang in a tree (`TreeNode`): an activity can create a sub-graph, and the parent is not accepting until its sub-graphs are.

```csharp
var graph = new DCR_Engine("EXAMPLE");
var a = graph.AddActivity("A", DCR_Builder.Methods.NoAction, role: "clerk", pending: true);
var b = graph.AddActivity("B", DCR_Builder.Methods.NoAction, role: "clerk");
graph.AddRule(a, b, RuleType.CONDITION);
graph.AddRule(a, b, RuleType.RESPONSE, duration: TimeSpan.FromMinutes(10));
graph.Start();                    // after Start() the graph cannot be changed

graph.Execute(a);                 // B is now enabled, and pending for 10 minutes
graph.IsAcceptingState();         // false, until B is executed
```

The second argument of `AddActivity` is what happens when the activity is executed: a method that gets the graph and returns whether it succeeded. Most activities only need `NoAction`. The engine is not thread-safe: use a graph from one thread at a time.

## The example: a flower shop

The graphs are built in `DCR.Core/DCR_Builder.cs`.

**The shop** is opened and closed. While it is open it receives orders.

- *Open shop* is pending at the start, and includes *Receive order* and *Close shop*.
- *Open shop* makes *Close shop* pending: an open shop has to be closed again.
- *Close shop* excludes *Receive order*, and includes *Open shop* again.

**An order** is a sub-graph of the shop. *Receive order* creates one, called `ORDER-` and four characters.

- *Pick flowers* is pending at the start.
- *Make bouquet* can be done 5 seconds after *Pick flowers* (a condition with a delay).
- *Deliver* needs the bouquet and the payment, and has to happen within 5 seconds after the bouquet is made.
- *Cancel order* excludes the rest.
- When the order is delivered or cancelled, and nothing is pending, it removes itself from the shop.

## Running it

### With a window

```bash
dotnet run --project DCR
```

Press *Start shop*, then open the shop with *Open shop*, and receive an order. The order appears as a sub-graph of the shop. The window also starts the HTTP API, so you can drive the same graphs from outside while you look at them.

### Without a window

```bash
dotnet run --project DCR.Server --no-launch-profile
```

Or in Docker, from the repository root:

```bash
docker build -f DCR.Server/Dockerfile -t dcr-server .
docker run -p 5020:8080 dcr-server
```

| Environment variable | Default | What |
|---|---|---|
| `DCR_API_URL` | `http://localhost:5020` (in Docker `http://0.0.0.0:8080`) | Where the API listens |
| `SIDDHI_DCR_URL` | `http://localhost:7172/dcr` | Where the program sends what happens in the graphs |

The window and the program without a window listen on the same port, so only one of them can run at a time.

## The HTTP API

| Request | Result |
|---|---|
| `POST /events` | An event from outside, see below. `200` if it was executed, `409` if the graphs do not allow it |
| `GET /graphs` | The tree of running graphs |
| `GET /graphs/{graphId}` | One graph: its activities with their state, its data, parent and children, and whether it is accepting |
| `POST /graphs?definition=shop&key=main` | Starts a graph by hand |
| `POST /graphs/{graphId}/events/{activity}` | Executes an activity in one graph |
| `POST /graphs/{graphId}/violations/accept` | Accepts overdue deadlines |
| `GET /log` | What has happened in the program |
| `GET /definitions` | The processes the program can run |
| `GET /health` | Liveness check |

### Events in

An event names a process, a key and an activity:

```json
{"process": "shop", "key": "main", "activity": "Open shop"}
```

- No graph runs for the key, and the activity is the one that starts the process: a new graph is started, and the activity is executed in it.
- A graph runs for the key: the activity is executed in it, if the graph allows it.
- Otherwise the event is rejected.

An event can also have a `graph_id` (for exactly this graph), a `request_id` (sent back with the result), a `message` (shown in the window and kept in the log) and `data` (see below). `{"event": {...}}`, the way Siddhi's JSON sink sends it, is accepted too.

| Process | Key | Started by |
|---|---|---|
| `shop` | anything, e.g. `main` | *Open shop*, or the button *Start shop* |
| `order` | the order's four characters | only the shop, by *Receive order* |

A graph that another graph created is found by its own process and key, like any other: `{"process": "order", "key": "3f2a", "activity": "Pick flowers"}`.

### What happened, out

Everything that happens in a graph is posted to `SIDDHI_DCR_URL`, also what a user does in the window:

```json
{
  "process": "order", "key": "3f2a", "graph_id": "…", "graph": "ORDER-3f2a",
  "activity": "Pick flowers", "role": "florist",
  "status": "executed", "error": "", "request_id": "", "timestamp": "…",
  "parent": "SHOP MAIN", "data": "{\"customer\":\"Anna\",\"flowers\":\"roses\"}"
}
```

| Status | Meaning |
|---|---|
| `executed` | An activity was executed |
| `rejected` | An event from outside was not allowed. The reason is in `error` |
| `closed` | A graph has left the program: it finished, or it was removed in the window |
| `started` | The program has just started and runs no graphs |

`parent` is the graph the graph hangs under at that moment. A graph that removes itself on its last activity (a delivered order) is announced with an empty `parent` for that activity. The program never waits for the receiver: if nobody listens, the events are dropped.

### Data

Every graph has a small dictionary of keys and values, all text, with what is known about the case. Data that comes with an event is added to the graph's data. A graph that another graph creates starts with a copy of that graph's data, so an order knows who ordered what. Everything a graph does is sent out with its data. The engine itself has no data, and no rule can look at it.

## Siddhi

Siddhi does not have to be changed to work with the program. The two only meet over HTTP:

- **Siddhi → DCR:** an `http` sink that posts to `/events`.
- **DCR → Siddhi:** an `http` source that the program posts to (`SIDDHI_DCR_URL`).

`examples/siddhi/FlowerShopApp.siddhi` is an example. Customers place orders with Siddhi, Siddhi sends them to the shop as *Receive order*, and Siddhi logs when an order is delivered, or when the shop rejects one.

```bash
docker compose up -d                     # Siddhi, with the DCR program as the window
docker compose --profile server up -d    # Siddhi and the DCR program without a window
```

Then open the shop and place an order:

```bash
curl -X POST localhost:5020/events -H "Content-Type: application/json" -d '{"process":"shop","key":"main","activity":"Open shop"}'
curl -X POST localhost:7171/orders -H "Content-Type: application/json" -d '{"customer":"Anna","flowers":"roses"}'
```

Siddhi's log (`docker logs dcr-flowershop-siddhi`) shows what it hears back, e.g. that `ORDER-3f2a` is delivered to Anna.

| Port | What |
|---|---|
| 5020 | The DCR program (the window or the server) |
| 7171 | Siddhi `/orders`: customers' orders |
| 7172 | Siddhi `/dcr`: what the DCR program executed, rejected or closed |

## Adding a process

1. Build the graph in `DCR.Core/DCR_Builder.cs`.
2. Add one line to `DCR.Server/ProcessDefinitions.cs`: the name events use, the activity that starts it, and the method that builds it. A graph that only another graph creates has no build method. It announces itself with `DCR_Builder.GraphSpawned` when it is created.

## Tests

```bash
dotnet test DCR.Tests
```

## Limitations

- Graphs live in memory. They are gone when the program stops.
- An activity has no data of its own, and a rule cannot look at data.
- Nesting is not part of the engine. A rule to a group is written as one rule to each activity in it.

## License

MIT, see [LICENSE](LICENSE). The engine was first used in a course project at DTU (02268 Process-oriented and Event-driven Software Systems), where it ran the handling of disruptions on S-train lines together with Siddhi and Camunda.
