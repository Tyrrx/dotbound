using Architecture;
using Clean.Domain.Ordering;

namespace Clean.Application;

[Dto("Ordering")]
public record PlaceOrderRequest(decimal Amount, string Currency);

[UseCase("Ordering")]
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
