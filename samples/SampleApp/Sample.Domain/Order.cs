namespace Sample.Domain;

// Entidade de domínio: sem dependências de infraestrutura.
public class Order
{
    private readonly List<OrderLine> _lines = new();

    public Order(Guid id) { Id = id; }

    public Guid Id { get; }
    public IReadOnlyList<OrderLine> Lines => _lines;
    public decimal Total => _lines.Sum(l => l.Subtotal());

    public void AddLine(string product, int quantity, decimal price)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        _lines.Add(new OrderLine(product, quantity, price));
    }
}

public record OrderLine(string Product, int Quantity, decimal Price)
{
    public decimal Subtotal() => Quantity * Price;
}

public interface IOrderRepository
{
    Task SaveAsync(Order order);
    Task<Order?> FindAsync(Guid id);
}
