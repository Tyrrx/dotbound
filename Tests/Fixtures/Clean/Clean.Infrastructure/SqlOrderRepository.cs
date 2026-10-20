using Architecture;
using Clean.Domain.Ordering;

namespace Clean.Infrastructure;

[Adapter("Ordering")]
public class SqlOrderRepository : IOrderRepository
{
    readonly Dictionary<Guid, Order> _rows = [];
    public Order? Find(Guid id) => _rows.GetValueOrDefault(id);
    public void Add(Order order) => _rows[order.Id] = order;
}
