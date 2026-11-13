using Microsoft.Extensions.Configuration;
using Sample.App.Infrastructure;
using Sample.Domain;

namespace Sample.App.Application;

public class OrderService
{
    private readonly IOrderRepository _repository;
    private readonly int _maxItems;

    public OrderService(IOrderRepository repository, IConfiguration configuration)
    {
        _repository = repository;
        _maxItems = configuration.GetValue<int>("Orders:MaxItems");
    }

    public async Task<Order> PlaceAsync(IEnumerable<(string Product, int Quantity, decimal Price)> items)
    {
        var order = new Order(Guid.NewGuid());
        foreach (var (product, quantity, price) in items.Take(_maxItems))
            order.AddLine(product, quantity, price);

        await _repository.SaveAsync(order);
        return order;
    }

    // Violação de camada proposital (Application → Infrastructure), para demonstrar find_layer_violations.
    public static OrderService CreateDefault(IConfiguration configuration)
        => new(new SqlOrderRepository(configuration), configuration);
}
