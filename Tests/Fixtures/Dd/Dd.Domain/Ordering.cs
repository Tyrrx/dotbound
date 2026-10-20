using Architecture;

[assembly: BoundedContext("Ordering", Subdomain.Core, Namespaces = new[] { "Dd.Domain.Ordering*" })]

namespace Dd.Domain.Ordering;

[AggregateRoot(Members = new[] { typeof(OrderLine) }, Events = new[] { typeof(OrderPlacing) }, Repository = typeof(IOrderLineRepository))]
public class Order                                   // AnemicEntity, AggregateHeldByReference + UndeclaredContextDependency via Invoice
{
    public Guid Id { get; set; }
    public Dd.Domain.Billing.Invoice? Invoice { get; set; }
}
public class OrderLine { public Guid Id { get; set; } public void Rename(string name) { } }
[ValueObject]
public class Money { public decimal Amount { get; set; } }          // ValueObjectWithoutValueSemantics: mutable, no value equality
public record OrderPlacing(Guid OrderId);                           // DomainEventNotAFact: not past tense
public class OrderManager { }                                        // TechnicalNameInDomain, ModelUnclassifiedType
public class Stray { }                                               // ModelUnclassifiedType
public interface IOrderLineRepository { OrderLine? Find(Guid id); } // RepositoryForNonRoot
[Repository]
public class OrderLineRepository : IOrderLineRepository { public OrderLine? Find(Guid id) => null; } // RepositoryMisplaced: implementation in Domain
