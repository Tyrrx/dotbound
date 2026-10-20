using Architecture;

[assembly: BoundedContext("Ordering", Subdomain.Core, Namespaces = new[] { "Dd.Domain.Ordering*" })]

namespace Dd.Domain.Ordering;

[AggregateRoot(Members = new[] { typeof(OrderLine) }, Events = new[] { typeof(OrderPlacing) }, Repository = typeof(IOrderLineRepository))]
public class Order                                   // DDD002 anemic, DDD001 + DDD008 via Invoice
{
    public Guid Id { get; set; }
    public Dd.Domain.Billing.Invoice? Invoice { get; set; }
}
public class OrderLine { public Guid Id { get; set; } public void Rename(string name) { } }
[ValueObject]
public class Money { public decimal Amount { get; set; } }          // DDD003 mutable, no value equality
public record OrderPlacing(Guid OrderId);                           // DDD004 not past tense
public class OrderManager { }                                        // DDD007, META002
public class Stray { }                                               // META002
public interface IOrderLineRepository { OrderLine? Find(Guid id); } // DDD005 exposes non-root entity
[Repository]
public class OrderLineRepository : IOrderLineRepository { public OrderLine? Find(Guid id) => null; } // DDD006 impl in Domain
