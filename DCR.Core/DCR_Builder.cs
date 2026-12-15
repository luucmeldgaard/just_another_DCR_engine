using DCR.Core.Components;

namespace DCR.Core
{
    public static class DCR_Builder
    {
        /* Raised when an activity has created a sub-graph: the new graph, the process it is an
         * instance of, and its key, e.g. (ORDER-3f2a, "order", "3f2a"). The graph hangs under
         * the graph that created it, but to the outside world it is an ordinary graph of that
         * process. Whoever runs the graphs listens to this to know what the new graph is.
         */
        public static event Action<DCR_Engine, string, string>? GraphSpawned;

        // Here you can assemble a tested DCR graph and return it.
        // The example is a flower shop: the shop takes orders, and every order is a graph of its own.
        public static class Assemble
        {
            // The shop. It is opened and closed, and while it is open it receives orders.
            public static DCR_Engine Shop(string name = "SHOP")
            {
                return BuildShop(name);
            }

            // One order, as a sub-graph of the shop that received it.
            public static DCR_Engine Order(DCR_Engine parent)
            {
                return BuildOrder(parent);
            }

            // What the graph for an order is called.
            public static string OrderName(string key)
            {
                return "ORDER-" + key;
            }

            private static DCR_Engine BuildShop(string name)
            {
                DCR_Engine shop = new DCR_Engine(name);

                // Activities
                var openShop = shop.AddActivity("Open shop", Methods.NoAction, role: "florist", pending: true);
                var receiveOrder = shop.AddActivity("Receive order", Methods.SpawnOrder, role: "florist", included: false);
                var closeShop = shop.AddActivity("Close shop", Methods.NoAction, role: "florist", included: false);

                // Open shop
                shop.AddRule(openShop, receiveOrder, RuleType.INCLUDE);
                shop.AddRule(openShop, closeShop, RuleType.INCLUDE);
                shop.AddRule(openShop, closeShop, RuleType.RESPONSE);
                shop.AddRule(openShop, openShop, RuleType.EXCLUDE);

                // Close shop
                shop.AddRule(closeShop, receiveOrder, RuleType.EXCLUDE);
                shop.AddRule(closeShop, closeShop, RuleType.EXCLUDE);
                shop.AddRule(closeShop, openShop, RuleType.INCLUDE);

                shop.Start();
                return shop;
            }

            private static DCR_Engine BuildOrder(DCR_Engine parent)
            {
                string key = Guid.NewGuid().ToString().Substring(0, 4);
                var order = new DCR_Engine(OrderName(key));

                // Activities
                var pickFlowers = order.AddActivity("Pick flowers", Methods.NoAction, role: "florist", pending: true);
                var makeBouquet = order.AddActivity("Make bouquet", Methods.NoAction, role: "florist");
                var takePayment = order.AddActivity("Take payment", Methods.NoAction, role: "florist");
                var deliver = order.AddActivity("Deliver", Methods.NoAction, role: "courier");
                var cancel = order.AddActivity("Cancel order", Methods.NoAction, role: "florist");

                // Pick flowers: the bouquet can be made 5 seconds after the flowers are picked
                order.AddRule(pickFlowers, makeBouquet, RuleType.CONDITION, duration: TimeSpan.FromSeconds(5));

                // Make bouquet: then it has to be delivered within 5 seconds
                order.AddRule(makeBouquet, deliver, RuleType.CONDITION);
                order.AddRule(makeBouquet, deliver, RuleType.RESPONSE, duration: TimeSpan.FromSeconds(5));

                // Take payment
                order.AddRule(takePayment, deliver, RuleType.CONDITION);

                // Deliver
                order.AddRule(deliver, cancel, RuleType.EXCLUDE);

                // Cancel order
                order.AddRule(cancel, pickFlowers, RuleType.EXCLUDE);
                order.AddRule(cancel, makeBouquet, RuleType.EXCLUDE);
                order.AddRule(cancel, deliver, RuleType.EXCLUDE);

                // When the order is delivered or cancelled, and nothing is pending, it is finished:
                // it removes itself from the shop.
                order.ActivityExecuted += activity =>
                {
                    if ((activity.Id == deliver.Id || activity.Id == cancel.Id) && order.IsAcceptingState())
                    {
                        order.node.GetParent()?.RemoveChild(order.node);
                    }
                };

                order.Start();
                parent.node.AddChild(order.node);
                GraphSpawned?.Invoke(order, "order", key);
                return order;
            }
        }


        /* All the methods that may be used by the assembler class.
         * These are meant to be executed by the activity holding a reference
         * to any of these methods. All methods must be Func.
         * Method execution happens through the DCR_Engine in the Execute method.
         *
         * If you want to test any of these methods separately from the UI and the DCR graph,
         * it is recommended to execute these methods directly.
        */
        public static class Methods
        {
            // For activities where the graph only has to decide what is allowed.
            public static ActivityResult NoAction(DCR_Engine graph, Guid id)
            {
                return new ActivityResult(true);
            }

            // Receive order: a new order graph under the shop.
            public static ActivityResult SpawnOrder(DCR_Engine graph, Guid id)
            {
                Assemble.Order(graph);
                return new ActivityResult(true);
            }
        }
    }
}
