namespace Shop.Domain.Orders
{
    public class Order
    {
        public Shop.Domain.Sales.Money Total = new();
        public Shop.Infrastructure.SqlOrders Store = new();      // CA001
        public Microsoft.AspNetCore.Http.HttpContext? Ctx;       // CA002
    }
}
namespace Shop.Domain.Sales
{
    public class Money { public Shop.Domain.Orders.Order? Origin; }   // CA003 namespace cycle
}
