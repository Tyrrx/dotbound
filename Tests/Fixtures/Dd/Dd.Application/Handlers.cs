using Architecture;

namespace Dd.Application;

[UseCase("Ordering")]
public class PlaceOrderHandler
{
    // UseCaseLeaksFrameworkType, FrameworkInInnerLayer, NewOutsideCompositionRoot
    public Microsoft.AspNetCore.Http.HttpContext? Handle(Dd.Domain.Ordering.Order order)
    {
        _ = new Dd.Infrastructure.SqlStore();
        return null;
    }
}
[Repository("Billing")]
public interface IInvoiceRepository { Dd.Domain.Billing.Invoice? Find(Guid id); }   // RepositoryMisplaced: interface outside Domain
