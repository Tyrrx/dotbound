namespace Shop.Domain.Orders
{
    public class Order
    {
        public Shop.Domain.Sales.Money Total = new();
        public Shop.Infrastructure.SqlOrders Store = new();      // DependencyPointsOutward
        public Microsoft.AspNetCore.Http.HttpContext? Ctx;       // FrameworkInInnerLayer
    }
}
namespace Shop.Domain.Sales
{
    public class Money { public Shop.Domain.Orders.Order? Origin; }   // DependencyCycle (namespaces)
}
