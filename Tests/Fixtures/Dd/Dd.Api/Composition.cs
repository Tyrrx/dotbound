namespace Dd.Api;
public class Composition { public object Build() => new Dd.Infrastructure.SqlStore(); }   // allowed: composition root
