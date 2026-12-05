using Stripe;

namespace MovieShop.OrderService.Services;

public interface IStripeService
{
    Task<string> CreatePaymentIntent(decimal amount, int userId, string currency = StripeService.Currency);
    Task<PaymentIntent> GetPaymentIntent(string paymentIntentId);
    Task<bool> ConfirmPaymentIntent(string paymentIntentId);

    /// <summary>
    /// A PaymentIntentet csak akkor adja vissza, ha sikeres, a rendszer pénznemében
    /// van, és ugyanaz a felhasználó hozta létre, aki most a rendelést leadja.
    /// Minden más esetben null.
    /// </summary>
    Task<PaymentIntent?> GetSucceededPaymentIntentAsync(string paymentIntentId, int userId);
}

/// <summary>
/// A Stripe integráció az Order Service-hez tartozik, mert a fizetés a rendelési
/// folyamat része. Az Auction Service saját Stripe-kapcsolattal rendelkezik a
/// megnyert aukciók kifizetéséhez — ez szándékos: a két fizetési folyamat
/// függetlenül fejleszthető és skálázható.
/// </summary>
public class StripeService : IStripeService
{
    public const string Currency = "huf";

    /// <summary>
    /// A Stripe által elfogadott legkisebb terhelés forintban (docs.stripe.com/currencies).
    /// Ennél kisebb kosárra nem indul fizetés: a különbözetet nem terheljük a vásárlóra.
    /// </summary>
    public const int MinimumAmountHuf = 175;

    private const string UserIdMetadataKey = "userId";

    private readonly ILogger<StripeService> _logger;

    public StripeService(ILogger<StripeService> logger) => _logger = logger;

    /// <summary>
    /// Fizethető-e a kosár: a végösszeg legalább a Stripe-minimum. A terhelt összeg mindig
    /// pontosan a kosár végösszege; a fizetés indítása és a rendelés ellenőrzése is ezt használja.
    /// </summary>
    public static bool MeetsMinimum(int cartTotal) => cartTotal >= MinimumAmountHuf;

    public async Task<string> CreatePaymentIntent(decimal amount, int userId, string currency = Currency)
    {
        var options = new PaymentIntentCreateOptions
        {
            Amount = (long)(amount * 100),
            Currency = currency,
            PaymentMethodTypes = ["card"],
            // A rendeléskor ebből ellenőrizzük, hogy a fizetés ehhez a felhasználóhoz tartozik
            Metadata = new Dictionary<string, string> { [UserIdMetadataKey] = userId.ToString() }
        };

        var paymentIntent = await new PaymentIntentService().CreateAsync(options);
        return paymentIntent.ClientSecret;
    }

    public Task<PaymentIntent> GetPaymentIntent(string paymentIntentId)
        => new PaymentIntentService().GetAsync(paymentIntentId);

    public async Task<bool> ConfirmPaymentIntent(string paymentIntentId)
    {
        try
        {
            var paymentIntent = await new PaymentIntentService().GetAsync(paymentIntentId);
            return paymentIntent.Status == "succeeded";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A fizetés ellenőrzése sikertelen: {PaymentIntentId}", paymentIntentId);
            return false;
        }
    }

    public async Task<PaymentIntent?> GetSucceededPaymentIntentAsync(string paymentIntentId, int userId)
    {
        try
        {
            var paymentIntent = await new PaymentIntentService().GetAsync(paymentIntentId);

            var ownedByUser = paymentIntent.Metadata != null
                && paymentIntent.Metadata.TryGetValue(UserIdMetadataKey, out var owner)
                && owner == userId.ToString();

            if (paymentIntent.Status == "succeeded"
                && string.Equals(paymentIntent.Currency, Currency, StringComparison.OrdinalIgnoreCase)
                && ownedByUser)
            {
                return paymentIntent;
            }

            _logger.LogWarning(
                "Elutasított fizetés {PaymentIntentId}: állapot {Status}, pénznem {Currency}, saját: {Owned}",
                paymentIntentId, paymentIntent.Status, paymentIntent.Currency, ownedByUser);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A fizetés ellenőrzése sikertelen: {PaymentIntentId}", paymentIntentId);
            return null;
        }
    }
}
