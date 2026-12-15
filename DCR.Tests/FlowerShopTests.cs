using DCR.Core;

namespace DCR.Tests
{
    // The flower shop example in DCR_Builder.
    public class FlowerShopTests
    {
        private static bool Run(DCR_Engine graph, string activity)
        {
            var found = graph.GetAllIncludedActivities().SingleOrDefault(a => a.Name == activity);
            return found is not null && graph.Execute(found).Success;
        }

        private static (DCR_Engine root, DCR_Engine shop) OpenShop()
        {
            var root = new DCR_Engine("ROOT");
            root.Start();
            var shop = DCR_Builder.Assemble.Shop();
            root.node.AddChild(shop.node);
            Assert.True(Run(shop, "Open shop"));
            return (root, shop);
        }

        [Fact]
        public void OrdersAreOnlyReceivedWhileTheShopIsOpen()
        {
            var shop = DCR_Builder.Assemble.Shop();
            Assert.False(Run(shop, "Receive order"));

            Assert.True(Run(shop, "Open shop"));
            Assert.True(Run(shop, "Receive order"));

            Assert.True(Run(shop, "Close shop"));
            Assert.False(Run(shop, "Receive order"));
        }

        [Fact]
        public void ReceivingAnOrderCreatesAnOrderGraphUnderTheShop()
        {
            var (_, shop) = OpenShop();
            var spawned = new List<(string process, string key)>();
            void Listen(DCR_Engine graph, string process, string key) => spawned.Add((process, key));
            DCR_Builder.GraphSpawned += Listen;
            try
            {
                Assert.True(Run(shop, "Receive order"));
            }
            finally
            {
                DCR_Builder.GraphSpawned -= Listen;
            }

            var order = Assert.Single(shop.node.GetChildren()).graph;
            var (process, key) = Assert.Single(spawned);
            Assert.Equal("order", process);
            Assert.Equal(DCR_Builder.Assemble.OrderName(key), order.name);
        }

        [Fact]
        public void TheBouquetCanOnlyBeMadeFiveSecondsAfterTheFlowersArePicked()
        {
            var (_, shop) = OpenShop();
            Assert.True(Run(shop, "Receive order"));
            var order = shop.node.GetChildren()[0].graph;

            Assert.True(Run(order, "Pick flowers"));
            Assert.False(Run(order, "Make bouquet"));
        }

        [Fact]
        public void ACancelledOrderLeavesTheShop()
        {
            var (_, shop) = OpenShop();
            Assert.True(Run(shop, "Receive order"));
            var order = shop.node.GetChildren()[0].graph;

            Assert.True(Run(order, "Pick flowers"));
            Assert.True(Run(order, "Cancel order"));

            Assert.Empty(shop.node.GetChildren());
        }
    }
}
