using Clean.Domain.Ordering;

namespace Clean.Application;

public record PlaceOrderRequest(decimal Amount, string Currency);

public class PlaceOrderHandler(IOrderRepository orders)
{
    public Guid Handle(PlaceOrderRequest request)
    {
        var order = new Order();
        order.Place(new Money(request.Amount, request.Currency));
        orders.Add(order);
        return order.Id;
    }
}
