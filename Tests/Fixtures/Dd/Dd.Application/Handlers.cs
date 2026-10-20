using Architecture;

namespace Dd.Application;

[UseCase("Ordering")]
public class PlaceOrderHandler
{
    // CA005 framework type in signature, CA002 framework use, CA006 new of Infrastructure outside the root
    public Microsoft.AspNetCore.Http.HttpContext? Handle(Dd.Domain.Ordering.Order order)
    {
        _ = new Dd.Infrastructure.SqlStore();
        return null;
    }
}
[Repository("Billing")]
public interface IInvoiceRepository { Dd.Domain.Billing.Invoice? Find(Guid id); }   // DDD006 interface outside Domain
