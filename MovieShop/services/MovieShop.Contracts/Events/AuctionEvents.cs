namespace MovieShop.Contracts.Events;

/// <summary>
/// Az Auction Service publikálja, amikor egy aukció nyertese kifizette a relikvia
/// vételárát. A megnyert relikvia nem jár filmhez való hozzáféréssel, ezért jelenleg
/// nincs fogyasztója; későbbi bővítéshez (például a kiszállítás indításához) publikálódik.
/// </summary>
public record AuctionPaid
{
    public required int AuctionId { get; init; }
    public required int WinnerUserId { get; init; }

    /// <summary>A film, amelyhez a relikvia kapcsolódik; null, ha önálló gyűjtői tárgy.</summary>
    public int? MovieId { get; init; }

    public decimal Amount { get; init; }
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Aukció lezárult. Jelenleg naplózási és későbbi értesítési célt szolgál
/// (e-mail a nyertesnek); a licitelés valós idejű frissítése továbbra is
/// közvetlenül a SignalR hubon megy, nem üzenetsoron.
/// </summary>
public record AuctionEnded
{
    public required int AuctionId { get; init; }
    public int? WinnerUserId { get; init; }
    public int? MovieId { get; init; }
    public decimal FinalPrice { get; init; }
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
