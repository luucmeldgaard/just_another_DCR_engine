using DCR.Core;

namespace DCR.Server
{
    /* A kind of graph the program can run.
     *
     *   Name           what an event calls the process, e.g. "shop"
     *   StartActivity  an event with this activity starts a new graph when none is
     *                  running for the key. Null: the graph is not started by an event.
     *   Build          builds the graph for a key. Null for a graph that another graph creates.
     *
     * A graph that another graph creates (an order, created by the shop) cannot be started from
     * outside or by hand. Once it exists, events find it by its process and key like any other.
     */
    public sealed record ProcessDefinition(string Name, string? StartActivity, Func<string, DCR_Engine>? Build)
    {
        public bool CreatedByGraph => Build is null;
    }

    /* The graphs the program can run. The graphs themselves are put together in
     * DCR_Builder. To make another graph available, build it there and add one line here.
     */
    public static class ProcessDefinitions
    {
        private static readonly Dictionary<string, ProcessDefinition> definitions = new()
        {
            // The flower shop. "Open shop" from outside starts one for the key. It can also be
            // started by hand, with the button "Start shop" in the app.
            ["shop"] = new ProcessDefinition(
                "shop", "Open shop", key => DCR_Builder.Assemble.Shop(key == "" ? "SHOP" : "SHOP " + key.ToUpperInvariant())),

            // An order. The shop creates one when it receives an order. The key is the order's id, e.g. "3f2a".
            ["order"] = new ProcessDefinition("order", null, null),
        };

        public static IReadOnlyCollection<ProcessDefinition> All => definitions.Values;

        public static ProcessDefinition? Find(string? name)
        {
            return name is not null && definitions.TryGetValue(name, out ProcessDefinition? definition) ? definition : null;
        }
    }
}
