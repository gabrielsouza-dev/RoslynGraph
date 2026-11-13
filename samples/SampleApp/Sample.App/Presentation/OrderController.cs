using Sample.App.Application;

namespace Sample.App.Presentation;

public class OrderController(OrderService service)
{
    public async Task<string> Post(string product, int quantity, decimal price)
    {
        var order = await service.PlaceAsync([(product, quantity, price)]);
        return $"{order.Id}: {order.Total}";
    }
}
