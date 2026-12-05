namespace CsFixture;

public interface IRepository<T>
{
    T Get(int id);
    void Save(T item);
    int Count { get; }
}

public interface IAudited
{
    void Audit();
}

public class Order
{
    public int Id { get; init; }
}

public abstract class AuditBase
{
    // AuditBase doesn't implement IAudited, but OrderRepository inherits this method
    // as its IAudited.Audit() implementation -> IMPLEMENTS AuditBase.Audit() -> IAudited.Audit().
    public void Audit() => Log("audit");

    protected static void Log(string message) => Console.WriteLine(message);
}

public class OrderRepository : AuditBase, IRepository<Order>, IAudited
{
    private readonly List<Order> _orders = new();                   // target-typed new() in a field initializer
    private readonly Dictionary<int, Order> _byId = CreateIndex();  // call in a field initializer
    private string? _note;

    public Order Get(int id) => _byId[id];                          // implicit impl; indexer access is not a call
    void IRepository<Order>.Save(Order item) => Add(item);          // explicit impl

    public int Count => CountOrders();                              // expression-bodied property
    public string Label { get; } = BuildLabel();                    // auto-property initializer

    public bool IsEmpty
    {
        get { return CountOrders() == 0; }                          // getter block body
    }

    public string? Note
    {
        get => _note;
        set => _note = Normalize(value);                            // setter expression body
    }

    public void Add(Order order)
    {
        Order copy = new() { Id = order.Id };                       // target-typed new() in a method
        _orders.Add(copy);
        Log("added");
    }

    private int CountOrders() => _orders.Count;
    private static Dictionary<int, Order> CreateIndex() => new();
    private static string BuildLabel() => "orders";
    private static string? Normalize(string? value) => value?.Trim();
}

public class ArchivedOrderRepository : OrderRepository
{
    public ArchivedOrderRepository() : base() { }                   // explicit base() call
}
