using Architecture;

[assembly: BoundedContext("Ordering", Subdomain.Core, Vision = "Customers place orders that the business can fulfil.", Namespaces = new[] { "Clean.Domain.Ordering*" })]

namespace Clean.Domain.Ordering;

[ValueObject]
public record Money(decimal Amount, string Currency);
public record OrderPlaced(Guid OrderId);

[AggregateRoot(Invariants = new[] { "An order has at least one line when placed" }, Events = new[] { typeof(OrderPlaced) }, Repository = typeof(IOrderRepository))]
[GlossaryTerm("Order", "A customer's request to buy goods.")]
public class Order
{
    readonly List<Money> _lines = [];
    public Guid Id { get; } = Guid.NewGuid();

    public OrderPlaced Place(Money line)
    {
        _lines.Add(line);
        return new OrderPlaced(Id);
    }
}

public interface IOrderRepository { Order? Find(Guid id); void Add(Order order); }
