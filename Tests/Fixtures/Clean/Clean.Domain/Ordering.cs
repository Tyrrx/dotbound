namespace Clean.Domain.Ordering;

public record Money(decimal Amount, string Currency);
public record OrderPlaced(Guid OrderId);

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
