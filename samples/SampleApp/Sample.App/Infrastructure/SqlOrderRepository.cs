using Microsoft.Extensions.Configuration;
using Sample.Domain;

namespace Sample.App.Infrastructure;

public class SqlOrderRepository : IOrderRepository
{
    private readonly Dictionary<Guid, Order> _store = new();
    private readonly string _connectionString;

    public SqlOrderRepository(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("Main") ?? "";
    }

    public Task SaveAsync(Order order)
    {
        _store[order.Id] = order;
        return Task.CompletedTask;
    }

    public Task<Order?> FindAsync(Guid id) => Task.FromResult(_store.GetValueOrDefault(id));
}
