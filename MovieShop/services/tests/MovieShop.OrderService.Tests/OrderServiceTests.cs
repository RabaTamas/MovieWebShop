using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MovieShop.Contracts.Events;
using MovieShop.OrderService.DTOs;
using MovieShop.OrderService.Models;
using MovieShop.OrderService.Services;

namespace MovieShop.OrderService.Tests;

public class OrderServiceTests : IDisposable
{
    private const int UserId = 7;

    private readonly OrdersDb _db = new();
    private readonly IUserServiceClient _userService = Substitute.For<IUserServiceClient>();
    private readonly IPublishEndpoint _publish = Substitute.For<IPublishEndpoint>();

    public OrderServiceTests()
    {
        _userService.CreateAddressAsync(Arg.Any<AddressDto>())
            .Returns(call =>
            {
                var a = call.Arg<AddressDto>();
                return new AddressDto { Id = 55, Street = a.Street, City = a.City, Zip = a.Zip };
            });
    }

    private Services.OrderService CreateService()
    {
        var context = _db.CreateContext();
        var cart = new ShoppingCartService(context, NullLogger<ShoppingCartService>.Instance);
        return new Services.OrderService(context, cart, _userService, _publish, NullLogger<Services.OrderService>.Instance);
    }

    private async Task PutInCartAsync(params int[] movieIds)
    {
        var cart = new ShoppingCartService(_db.CreateContext(), NullLogger<ShoppingCartService>.Instance);
        foreach (var id in movieIds)
            await cart.AddToCartAsync(UserId, id, 1);
    }

    private static OrderRequestDto Request(string? paymentIntentId = "pi_test", string street = "Fő utca 1.")
        => new()
        {
            BillingAddress = new AddressDto { Street = street, City = "Budapest", Zip = "1111" },
            PaymentIntentId = paymentIntentId
        };

    [Fact]
    public async Task CreateOrder_EmptyCart_ReturnsNull_AndCreatesNoAddress()
    {
        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 999);

        Assert.Null(order);
        await _userService.DidNotReceive().CreateAddressAsync(Arg.Any<AddressDto>());
    }

    [Fact]
    public async Task CreateOrder_PaidOrder_IsCompleted_ClearsCart_AndPublishesOrderCompleted()
    {
        _db.SeedMovie(1, "The Matrix", price: 999, discountedPrice: 799);
        _db.SeedMovie(2, "Inception", price: 1299);
        await PutInCartAsync(1, 2);

        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 799 + 1299);

        Assert.NotNull(order);
        Assert.Equal(nameof(OrderStatus.Completed), order.Status);
        Assert.Equal(799 + 1299, order.TotalPrice);
        Assert.Equal(2, order.Movies.Count);

        // A számlázási cím pillanatképként kerül a rendelésre
        Assert.Equal("Fő utca 1.", order.BillingAddress.Street);
        Assert.Equal(55, order.BillingAddress.Id);

        await using var context = _db.CreateContext();
        Assert.Equal(0, await context.ShoppingCartMovies.CountAsync());

        await _publish.Received(1).Publish(
            Arg.Is<OrderCompleted>(e => e.UserId == UserId
                                        && e.MovieIds.Count == 2
                                        && e.TotalPrice == 799 + 1299),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateOrder_PaidAmountDoesNotCoverCart_ReturnsNull_AndCreatesNoAddress()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        _db.SeedMovie(2, "Inception", price: 1299);
        await PutInCartAsync(1, 2);

        // Kisebb összegre nyitott fizetés, vagy a fizetés után kosárba tett újabb film
        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 999);

        Assert.Null(order);
        await _userService.DidNotReceive().CreateAddressAsync(Arg.Any<AddressDto>());
        await using var context = _db.CreateContext();
        Assert.Equal(0, await context.Orders.CountAsync());
        Assert.Equal(2, await context.ShoppingCartMovies.CountAsync());
    }

    [Fact]
    public async Task CreateOrder_PaidAmountMustEqualTheCartTotal_NoMinimumSurcharge()
    {
        _db.SeedMovie(1, "Short", price: 50);
        await PutInCartAsync(1);

        // A Stripe-minimumra kerekített (túlszámlázott) fizetésből nem jön létre rendelés
        Assert.Null(await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: StripeService.MinimumAmountHuf));
        Assert.True(StripeService.MeetsMinimum(StripeService.MinimumAmountHuf));
        Assert.False(StripeService.MeetsMinimum(StripeService.MinimumAmountHuf - 1));
    }

    [Fact]
    public async Task CreateOrder_PublishFailsAfterCommit_KeepsOrder_AndDoesNotCompensate()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        await PutInCartAsync(1);
        _publish.Publish(Arg.Any<OrderCompleted>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("broker down"));

        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 999);

        Assert.NotNull(order);
        await _userService.DidNotReceive().DeleteAddressAsync(Arg.Any<int>());
        await using var context = _db.CreateContext();
        Assert.Equal(1, await context.Orders.CountAsync());
    }

    [Fact]
    public async Task IsPaymentIntentUsed_DetectsReuse()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        await PutInCartAsync(1);
        await CreateService().CreateOrderFromCartAsync(UserId, Request("pi_once"), paidAmount: 999);

        Assert.True(await CreateService().IsPaymentIntentUsedAsync("pi_once"));
        Assert.False(await CreateService().IsPaymentIntentUsedAsync("pi_other"));
    }

    [Fact]
    public async Task CreateOrder_SamePaymentTwice_UniqueIndexRejectsSecond_AndCompensates()
    {
        // Két egyszerre érkező kérés mindkettő átjuthat az IsPaymentIntentUsed
        // ellenőrzésén — a második rendelést az egyedi index utasítja el
        _db.SeedMovie(1, "The Matrix", price: 999);
        await PutInCartAsync(1);
        Assert.NotNull(await CreateService().CreateOrderFromCartAsync(UserId, Request("pi_race"), paidAmount: 999));

        await PutInCartAsync(1);
        var second = await CreateService().CreateOrderFromCartAsync(UserId, Request("pi_race"), paidAmount: 999);

        Assert.Null(second);
        await _userService.Received(1).DeleteAddressAsync(55);
        await using var context = _db.CreateContext();
        Assert.Equal(1, await context.Orders.CountAsync());
    }

    [Fact]
    public async Task CreateOrder_AddressCreationFails_ReturnsNull_AndKeepsCart()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        await PutInCartAsync(1);
        _userService.CreateAddressAsync(Arg.Any<AddressDto>()).Returns((AddressDto?)null);

        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 999);

        Assert.Null(order);
        await using var context = _db.CreateContext();
        Assert.Equal(0, await context.Orders.CountAsync());
        Assert.Equal(1, await context.ShoppingCartMovies.CountAsync());
    }

    [Fact]
    public async Task CreateOrder_SaveFails_RollsBack_AndCompensatesAddress()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        await PutInCartAsync(1);

        // A User Service hibás (utca nélküli) címet ad vissza: a rendelés mentése a
        // NOT NULL kényszeren elbukik, a tranzakció visszagörgetődik
        _userService.CreateAddressAsync(Arg.Any<AddressDto>())
            .Returns(new AddressDto { Id = 99, Street = null!, City = "Budapest", Zip = "1111" });

        var order = await CreateService().CreateOrderFromCartAsync(UserId, Request(), paidAmount: 999);

        Assert.Null(order);

        // Saga-kompenzáció: a User Service-ben már létrehozott címet törölni kell
        await _userService.Received(1).DeleteAddressAsync(99);

        await using var context = _db.CreateContext();
        Assert.Equal(0, await context.Orders.CountAsync());
        Assert.Equal(1, await context.ShoppingCartMovies.CountAsync());
        await _publish.DidNotReceive().Publish(Arg.Any<OrderCompleted>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateStatus_CancelledToCompleted_PublishesOrderCompleted()
    {
        // Az admin visszaállít egy tévesen lemondott rendelést
        var orderId = _db.SeedOrder(UserId, OrderStatus.Cancelled, 1, 2);

        var ok = await CreateService().UpdateOrderStatusAsync(orderId, nameof(OrderStatus.Completed));

        Assert.True(ok);
        await _publish.Received(1).Publish(
            Arg.Is<OrderCompleted>(e => e.OrderId == orderId && e.MovieIds.Count == 2),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateStatus_CompletedToCancelled_RevokesOnlyMoviesNotOwnedElsewhere()
    {
        // Az 1-es filmet a felhasználó egy másik teljesített rendelésben is megvette
        _db.SeedOrder(UserId, OrderStatus.Completed, 1);
        var orderId = _db.SeedOrder(UserId, OrderStatus.Completed, 1, 2);

        var ok = await CreateService().UpdateOrderStatusAsync(orderId, nameof(OrderStatus.Cancelled));

        Assert.True(ok);
        await _publish.Received(1).Publish(
            Arg.Is<OrderRevoked>(e => e.OrderId == orderId
                                      && e.MovieIds.Count == 1
                                      && e.MovieIds[0] == 2
                                      && e.Reason == nameof(OrderStatus.Cancelled)),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Shipped")]
    [InlineData("Pending")]  // megszűnt állapotok: már nem állíthatók be
    [InlineData("Refunded")]
    public async Task UpdateStatus_UnknownStatus_ReturnsFalse_AndKeepsOrder(string status)
    {
        var orderId = _db.SeedOrder(UserId, OrderStatus.Completed, 1);

        var ok = await CreateService().UpdateOrderStatusAsync(orderId, status);

        Assert.False(ok);
        await using var context = _db.CreateContext();
        Assert.Equal(nameof(OrderStatus.Completed), (await context.Orders.SingleAsync()).Status);
    }

    [Fact]
    public async Task PurchasedMovies_CountOnlyCompletedOrders()
    {
        _db.SeedOrder(UserId, OrderStatus.Completed, 1);
        _db.SeedOrder(UserId, OrderStatus.Cancelled, 2);
        _db.SeedOrder(UserId + 1, OrderStatus.Completed, 3);

        var service = CreateService();

        Assert.Equal([1], await service.GetPurchasedMovieIdsAsync(UserId));
        Assert.True(await service.HasUserPurchasedMovieAsync(UserId, 1));
        Assert.False(await service.HasUserPurchasedMovieAsync(UserId, 2));
    }

    [Fact]
    public async Task GetOrders_EnrichesTitlesAndUserNameFromSnapshots()
    {
        _db.SeedMovie(1, "The Matrix", price: 999);
        _db.SeedOrder(UserId, OrderStatus.Completed, 1, 404);

        await using (var context = _db.CreateContext())
        {
            context.UserSnapshots.Add(new UserSnapshot { UserId = UserId, UserName = "neo", Email = "neo@zion.io" });
            await context.SaveChangesAsync();
        }

        var order = Assert.Single(await CreateService().GetOrdersByUserIdAsync(UserId));

        Assert.Equal("neo", order.UserName);
        Assert.Contains(order.Movies, m => m.MovieId == 1 && m.Title == "The Matrix");
        Assert.Contains(order.Movies, m => m.MovieId == 404 && m.Title == "Unknown movie");
    }

    public void Dispose() => _db.Dispose();
}
