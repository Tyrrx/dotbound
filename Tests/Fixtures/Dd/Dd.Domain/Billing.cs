using Architecture;

[assembly: BoundedContext("Billing", Subdomain.Supporting, Namespaces = new[] { "Dd.Domain.Billing*" })]
[assembly: GlossaryTerm("Gone", "A type that was deleted.", Context = "Billing", Symbols = new[] { typeof(Dd.Domain.Billing.Gone) })]   // ModelUnknownReference: no longer exists

namespace Dd.Domain.Billing;

[AggregateRoot]
public class Invoice { public Guid Id { get; } = Guid.NewGuid(); public void Pay() { } }
