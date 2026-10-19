using Clean.Application;
using Clean.Infrastructure;

namespace Clean.Api;

public class Composition { public PlaceOrderHandler Build() => new(new SqlOrderRepository()); }
