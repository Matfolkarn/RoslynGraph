namespace CsFixture;

// --- Explicit implementation next to a same-signature public method: two nodes, not one.
public interface ISaver
{
    void Save(Order order);
}

public class DualSaver : ISaver
{
    public void Save(Order order) { }
    void ISaver.Save(Order order) => Save(order);                   // CALLS explicit -> public (not a self-loop)
}

// --- User-defined operators and conversions are calls.
public readonly struct Money(decimal amount)
{
    public decimal Amount { get; } = amount;

    public static Money operator +(Money a, Money b) => new(a.Amount + b.Amount);
    public static implicit operator decimal(Money m) => m.Amount;
}

public static class Till
{
    public static decimal Total(Money a, Money b)
    {
        var sum = a + b;                                            // CALLS Money.op_Addition
        decimal value = sum;                                        // CALLS Money.op_Implicit
        return value;
    }
}

// --- Event accessors and event field initializers.
public class Ledger
{
    private readonly List<EventHandler> _handlers = [];

    public event EventHandler? Saved = MakeHandler();               // CALLS Saved -> MakeHandler()

    public event EventHandler Changed
    {
        add { Subscribe(value); }                                   // CALLS Changed -> Subscribe(EventHandler)
        remove { _handlers.Remove(value); }                         // CALLS Changed -> List<T>.Remove(T)
    }

    private void Subscribe(EventHandler handler) => _handlers.Add(handler);
    private static EventHandler MakeHandler() => (_, _) => { };
}

// --- Primary constructors: base(...) call and parameter REFERENCES.
public class Person(string name)
{
    public string Name { get; } = name;
}

public class Clerk(string name, Ledger ledger) : Person(Normalize(name))   // CALLS Person(string), Normalize(string); REFERENCES Ledger
{
    public Ledger Ledger { get; } = ledger;
    private static string Normalize(string value) => value.Trim();
}

// --- REFERENCES through generic arguments and arrays.
public class Archive
{
    public Task<Order> LoadAsync() => Task.FromResult(new Order());        // REFERENCES Task<TResult> and Order
    public Order[] All() => [];                                              // REFERENCES Order (array element)
    public Dictionary<int, List<Clerk>> ByDesk { get; } = new();             // REFERENCES Dictionary, List, Clerk
}
