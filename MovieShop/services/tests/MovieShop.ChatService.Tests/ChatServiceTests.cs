using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MovieShop.ChatService.Models;
using MovieShop.ChatService.Services;

namespace MovieShop.ChatService.Tests;

internal static class Groq
{
    public static JsonNode Answer(string text, string finish = "stop")
        => JsonNode.Parse(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = finish, message = new { role = "assistant", content = text } } }
        }))!;

    public static JsonNode ToolCall(string name, object args, string? content = null)
        => JsonNode.Parse(JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    finish_reason = "tool_calls",
                    message = new
                    {
                        role = "assistant",
                        content,
                        tool_calls = new[]
                        {
                            new { id = "call_1", type = "function", function = new { name, arguments = JsonSerializer.Serialize(args) } }
                        }
                    }
                }
            }
        }))!;

    /// <summary>A Groq elküldött kérése JSON-ként (a felhasználói prompt ellenőrzéséhez).</summary>
    public static string LastUserPrompt(IGroqClient groq)
    {
        var body = groq.ReceivedCalls().Last().GetArguments()[0]!;
        var json = JsonNode.Parse(JsonSerializer.Serialize(body))!;
        return json["messages"]!.AsArray().Last()!["content"]!.GetValue<string>();
    }
}

public class ChatServiceTests
{
    private readonly IServiceClients _services = Substitute.For<IServiceClients>();
    private readonly IGroqClient _groq = Substitute.For<IGroqClient>();
    private readonly ConversationService _conversations = new();

    private static readonly List<CatalogMovie> Catalog =
    [
        new() { Id = 1, Title = "The Matrix", Description = "Hacker", Price = 999, DiscountedPrice = 799, Categories = ["Action"],
                Reviews = [new CatalogReview { UserName = "neo", Content = "Kiváló" }, new CatalogReview { UserName = "", Content = "Jó" }] },
        new() { Id = 2, Title = "Inception", Description = "Álmok", Price = 1299, Categories = ["Thriller"] },
        new() { Id = 3, Title = "Notebook", Description = "Romantikus", Price = 600, Categories = ["Drama"] },
        new() { Id = 4, Title = "Project Hail Mary", Description = "Űrutazás", Price = 1390, Categories = ["Sci-Fi"],
                Reviews = [new CatalogReview { UserName = "peterparker", Content = "Rocky is the best mate" }] }
    ];

    public ChatServiceTests()
    {
        _services.GetCatalogAsync().Returns(Catalog);
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer(" Válasz "));
    }

    private ChatService.Services.ChatService Create() =>
        new(_services, _conversations, _groq, new ConfigurationBuilder().Build(), NullLogger<ChatService.Services.ChatService>.Instance);

    [Fact]
    public async Task MovieQuestion_SendsVerifiedMovieDataAndReviews_AndRemembersConversation()
    {
        var answer = await Create().GetContextualAnswer("Tell me about The Matrix", "s1");

        Assert.Equal("Válasz", answer);
        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("Movie: The Matrix", prompt);
        Assert.Contains("Price: 799 Ft", prompt);
        Assert.Contains("Review by neo", prompt);
        Assert.Contains("Review by Anonymous", prompt);
        Assert.Equal(2, _conversations.GetHistory("s1").Count);
    }

    [Fact]
    public async Task MovieWithoutReviews_SaysSo()
    {
        await Create().GetContextualAnswer("what is inception about", "s1");

        Assert.Contains("No reviews yet", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task UnknownMovie_IsAnsweredWithoutCallingTheModel()
    {
        var answer = await Create().GetContextualAnswer("Do you have Titanic?", "s1");

        Assert.Contains("we don't have 'titanic'", answer, StringComparison.OrdinalIgnoreCase);
        await _groq.DidNotReceive().SendAsync(Arg.Any<object>());
    }

    [Fact]
    public async Task LoggedInUser_GetsPersonalContext()
    {
        _services.GetUserInfoAsync(7).Returns(new UserInfo { UserName = "neo", Email = "neo@zion.io" });
        _services.GetUserContextAsync(7).Returns(new UserOrderContext
        {
            CartItems = [new CartItem { Title = "Inception", Quantity = 1, Price = 1299 }],
            RecentOrders = [new RecentOrder { Id = 5, OrderDate = DateTime.UtcNow, Status = "Completed", TotalPrice = 799, Movies = ["The Matrix"] }],
            PurchasedTitles = ["The Matrix"]
        });

        await Create().GetContextualAnswer("what's in my order history", "s1", "7");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("User: neo (neo@zion.io)", prompt);
        Assert.Contains("Cart Total: 1299 Ft", prompt);
        Assert.Contains("Order #5", prompt);
        Assert.Contains("ALL PURCHASED MOVIES (1 unique titles)", prompt);
    }

    [Fact]
    public async Task EmptyCartAndNoOrders_AreStatedExplicitly_AndMissingOrderServiceOmitsSection()
    {
        _services.GetUserContextAsync(7).Returns(new UserOrderContext());
        await Create().GetContextualAnswer("hello", "s1", "7");
        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("SHOPPING CART: Empty", prompt);
        Assert.Contains("RECENT ORDERS: No orders yet", prompt);

        _services.GetUserContextAsync(8).Returns((UserOrderContext?)null);
        await Create().GetContextualAnswer("hello", "s2", "8");
        Assert.DoesNotContain("SHOPPING CART", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task Recommendations_ExcludeOwnedMovies()
    {
        _services.GetUserContextAsync(7).Returns(new UserOrderContext { PurchasedMovieIds = [1], RecommendationContext = "AJÁNLÁS" });

        await Create().GetContextualAnswer("can you recommend something", "s1", "7");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("AJÁNLÁS", prompt);
        Assert.Contains("- Inception (1299 Ft)", prompt);
        Assert.DoesNotContain("- The Matrix", prompt);
    }

    [Fact]
    public async Task AskAiButtonQuestion_ListingShownTitles_StillGetsPersonalRecommendations()
    {
        _services.GetUserContextAsync(7).Returns(new UserOrderContext { PurchasedMovieIds = [1], RecommendationContext = "AJÁNLÁS" });

        await Create().GetContextualAnswer(
            "I already see these movies recommended on my recommendations page: Inception, Notebook. " +
            "What other movies would you suggest for me that are different from these?", "s1", "7");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("AJÁNLÁS", prompt);
        Assert.Contains("MOVIES AVAILABLE IN OUR SHOP", prompt);
        Assert.DoesNotContain("Movie: Inception", prompt);
    }

    [Fact]
    public async Task RecommendQuestionAboutOneMovie_WithoutForMe_StaysOnMovieBranch()
    {
        _services.GetUserContextAsync(7).Returns(new UserOrderContext());

        await Create().GetContextualAnswer("Would you recommend Inception?", "s1", "7");

        Assert.Contains("Movie: Inception", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task PopularMovies_UseSalesData_OrFallbackText()
    {
        _services.GetTopMoviesAsync(5).Returns([new TopMovie { Title = "The Matrix", OrderCount = 3, Price = 799 }], new List<TopMovie>());

        await Create().GetContextualAnswer("what is popular now", "s1");
        Assert.Contains("- The Matrix (3 orders, 799 Ft)", Groq.LastUserPrompt(_groq));

        await Create().GetContextualAnswer("show trending", "s2");
        Assert.Contains("no sales data yet", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task Categories_ListMatchingMovies_OrAllCategories()
    {
        _services.GetCategoriesAsync().Returns([new CategoryItem { Name = "Action" }, new CategoryItem { Name = "Drama" }, new CategoryItem { Name = "Comedy" }]);

        await Create().GetContextualAnswer("show me action films", "s1");
        Assert.Contains("Featured movies:\n- The Matrix (799 Ft)", Groq.LastUserPrompt(_groq));

        await Create().GetContextualAnswer("any comedy", "s2");
        Assert.Contains("Available movies: 0", Groq.LastUserPrompt(_groq));

        await Create().GetContextualAnswer("which genre do you offer", "s3");
        Assert.Contains("Available categories: Action, Drama, Comedy", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task FollowUpQuestion_ResolvesReferenceFromHistory()
    {
        _conversations.AddMessage("s1", "assistant", "I recommend the movie \"Inception\".");

        await Create().GetContextualAnswer("how much is it", "s1");

        Assert.Contains("Movie: Inception", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task FollowUpQuestion_DoesNotOverrideAnExplicitTitle_OrMatchInsideWords()
    {
        _conversations.AddMessage("s1", "assistant", "I recommend the movie \"Inception\".");

        // A kérdés maga megnevezi a filmet: az „it" erre utal, nem a korábbira
        await Create().GetContextualAnswer("tell me about the matrix, is it good?", "s1");
        Assert.Contains("Movie: The Matrix", Groq.LastUserPrompt(_groq));
        Assert.DoesNotContain("Movie: Inception", Groq.LastUserPrompt(_groq));

        // A „with" és a „title" szóban lévő „it" nem hivatkozás
        await Create().GetContextualAnswer("any film with a long title?", "s1");
        Assert.DoesNotContain("Inception", Groq.LastUserPrompt(_groq).Split("=== USER QUESTION ===")[^1]);
    }

    // A manuális tesztben talált hiba: a modell válasza idézőjel nélkül írta a címet,
    // ezért az „it" nem oldódott fel, és a modell azt mondta, a film nincs a kínálatban.
    [Fact]
    public async Task FollowUpQuestion_ResolvesUnquotedTitle_FromUserOrAssistantMessages()
    {
        _conversations.AddMessage("s1", "user", "Can I find Project Hail Mary in your webshop?");
        _conversations.AddMessage("s1", "assistant", "Yes, it is available for 1390 Ft.");

        await Create().GetContextualAnswer("Does it have any reviews?", "s1");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("Movie: Project Hail Mary", prompt);
        Assert.Contains("Review by peterparker", prompt);
        Assert.Contains("Does Project Hail Mary have any reviews?", prompt);
    }

    [Fact]
    public async Task FollowUpQuestion_UsesTheMostRecentlyMentionedMovie()
    {
        _conversations.AddMessage("s1", "assistant", "Inception is about dreams.");
        _conversations.AddMessage("s1", "assistant", "The Matrix is about hackers.");

        await Create().GetContextualAnswer("how much is it?", "s1");

        Assert.Contains("Movie: The Matrix", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task FollowUpQuestion_ResolvesTitleFromAgentAnswer()
    {
        // Az agent váltását a ChatController menti; a válasz félkövérrel írja a címet
        _conversations.AddMessage("s1", "user", "Do you have Inception?");
        _conversations.AddMessage("s1", "assistant", "Yes, **Inception** is available for 1099 Ft.");
        _conversations.AddMessage("s1", "user", "Search for Project Hail Mary");
        _conversations.AddMessage("s1", "assistant", "I've searched for **Project Hail Mary** in our catalog.");

        await Create().GetContextualAnswer("Does this movie have any reviews?", "s1");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("Movie: Project Hail Mary", prompt);
        Assert.Contains("Review by peterparker", prompt);
    }

    [Fact]
    public async Task QuestionAboutSeveralMovies_SendsDataOfEach()
    {
        await Create().GetContextualAnswer(
            "Does the Project Hail Mary movie have any reviews? Does The Matrix movie have any reviews?", "s1");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("Movie: Project Hail Mary", prompt);
        Assert.Contains("Review by peterparker", prompt);
        Assert.Contains("Movie: The Matrix", prompt);
        Assert.Contains("Review by neo", prompt);
    }

    [Fact]
    public void FindAllIn_ReturnsMoviesInOrder_WithoutTitlesContainedInLongerOnes()
    {
        List<CatalogMovie> catalog =
        [
            new() { Id = 1, Title = "The Matrix" },
            new() { Id = 2, Title = "The Matrix Reloaded" },
            new() { Id = 3, Title = "Inception" }
        ];

        var found = MovieTitleMatcher.FindAllIn("Compare Inception and The Matrix Reloaded", catalog);

        Assert.Equal([3, 2], found.Select(m => m.Id));
        Assert.Empty(MovieTitleMatcher.FindAllIn("nothing here", catalog));
    }

    [Fact]
    public async Task MisspelledTitle_IsStillRecognized()
    {
        await Create().GetContextualAnswer("Does Project Hali Mary have any reviews?", "s1");

        var prompt = Groq.LastUserPrompt(_groq);
        Assert.Contains("Movie: Project Hail Mary", prompt);
        Assert.Contains("Review by peterparker", prompt);
    }

    [Fact]
    public async Task MisspelledTitle_IsNotReportedAsMissing()
    {
        var answer = await Create().GetContextualAnswer("Do you have Project Hali Mary?", "s1");

        Assert.DoesNotContain("we don't have", answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Movie: Project Hail Mary", Groq.LastUserPrompt(_groq));
    }

    [Fact]
    public async Task ReasoningModel_GetsLargerTokenBudget_AndLowReasoningEffort()
    {
        await Create().GetContextualAnswer("hello", "s1");

        var body = JsonNode.Parse(JsonSerializer.Serialize(_groq.ReceivedCalls().Last().GetArguments()[0]))!;
        Assert.Equal("openai/gpt-oss-20b", body["model"]!.GetValue<string>());
        Assert.Equal(1024, body["max_tokens"]!.GetValue<int>());
        Assert.Equal("low", body["reasoning_effort"]!.GetValue<string>());
    }

    [Fact]
    public async Task NonReasoningModel_GetsNoReasoningEffort()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Groq:ChatModel"] = "llama-3.3-70b-versatile" })
            .Build();
        var service = new ChatService.Services.ChatService(_services, _conversations, _groq, config,
            NullLogger<ChatService.Services.ChatService>.Instance);

        await service.GetContextualAnswer("hello", "s1");

        var body = JsonNode.Parse(JsonSerializer.Serialize(_groq.ReceivedCalls().Last().GetArguments()[0]))!;
        Assert.Equal("llama-3.3-70b-versatile", body["model"]!.GetValue<string>());
        Assert.Null(body["reasoning_effort"]);
    }

    // A manuális tesztben talált hiba: a keret elfogyott, és a válasz mondat közben
    // („…titles like *In") szakadt meg, illetve egyszer teljesen üres volt.
    // A felhasználó mindig teljes választ kapjon: elfogyott keretnél egyszer újrakérdezünk
    // kétszeres kerettel, és ha az már befejeződik, a teljes válasz megy vissza.
    [Fact]
    public async Task TruncatedAnswer_IsRetriedWithLargerBudget_AndTheCompleteAnswerIsReturned()
    {
        _groq.SendAsync(Arg.Any<object>()).Returns(
            Groq.Answer("It is a sci-fi film. Given your interest in *In", "length"),
            Groq.Answer("It is a sci-fi film. Given your interest in Inception, you will love it."));

        var answer = await Create().GetContextualAnswer("hello", "s1");

        Assert.Equal("It is a sci-fi film. Given your interest in Inception, you will love it.", answer);
        var budgets = _groq.ReceivedCalls()
            .Select(c => JsonNode.Parse(JsonSerializer.Serialize(c.GetArguments()[0]))!["max_tokens"]!.GetValue<int>())
            .ToList();
        Assert.Equal([1024, 2048], budgets);
    }

    [Fact]
    public async Task TruncatedAnswer_IsCutAtLastCompleteSentence_OnlyIfTheRetryIsAlsoCut_AndEmptyAnswerGetsMessage()
    {
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("It is a sci-fi film. The only review is positive. Given your interest in *In", "length"));
        Assert.Equal("It is a sci-fi film. The only review is positive.", await Create().GetContextualAnswer("hello", "s1"));
        await _groq.Received(2).SendAsync(Arg.Any<object>());

        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("Given your interest in", "length"));
        Assert.StartsWith("I couldn't generate", await Create().GetContextualAnswer("hello", "s2"));

        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("   "));
        Assert.StartsWith("I couldn't generate", await Create().GetContextualAnswer("hello", "s3"));

        // Teljes (stop) válasznál nincs levágás, akkor sem, ha nem írásjellel végződik
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("Enjoy the movie :)"));
        Assert.Equal("Enjoy the movie :)", await Create().GetContextualAnswer("hello", "s4"));
    }

    [Fact]
    public async Task ModelErrors_AreTranslatedToFriendlyMessages()
    {
        _groq.SendAsync(Arg.Any<object>()).Returns<JsonNode>(_ => throw new GroqApiException("{\"error\":{}}"));
        Assert.Contains("having trouble", await Create().GetContextualAnswer("hello", "s1"));

        _groq.SendAsync(Arg.Any<object>()).Returns<JsonNode>(_ => throw new HttpRequestException());
        Assert.StartsWith("Technical error", await Create().GetContextualAnswer("hello", "s2"));

        _groq.SendAsync(Arg.Any<object>()).Returns(JsonNode.Parse("""{"choices":[{"message":{}}]}""")!);
        Assert.StartsWith("I couldn't generate", await Create().GetContextualAnswer("hello", "s3"));
    }

    [Fact]
    public async Task UserContextFailure_IsTolerated()
    {
        _services.GetUserInfoAsync(7).Returns<UserInfo?>(_ => throw new Exception("User Service down"));
        _services.GetUserContextAsync(7).Returns(new UserOrderContext());

        Assert.Equal("Válasz", await Create().GetContextualAnswer("hello", "s1", "7"));
    }
}

public class MovieTitleMatcherTests
{
    private static readonly List<CatalogMovie> Catalog =
    [
        new() { Id = 1, Title = "Project Hail Mary" },
        new() { Id = 2, Title = "Notebook" },
        new() { Id = 3, Title = "Up" },
        new() { Id = 4, Title = "Spider-Man: No Way Home" },
        new() { Id = 5, Title = "Schindler's List" },
        new() { Id = 6, Title = "Alien" },
        new() { Id = 7, Title = "Aliens" }
    ];

    [Theory]
    [InlineData("Tell me about PROJECT HAIL MARY!", 1)]       // kis- és nagybetű, írásjel
    [InlineData("is project hali mary good?", 1)]             // felcserélt betűk
    [InlineData("projct hail mary price", 1)]                 // kimaradt betű
    [InlineData("the notebok is romantic?", 2)]               // egy betű hiányzik
    [InlineData("spider man no way home tickets", 4)]         // kötőjel és kettőspont nélkül
    [InlineData("schindlers list", 5)]                        // aposztróf nélkül
    [InlineData("watch Aliens tonight", 7)]                   // pontos egyezésből a hosszabb nyer
    [InlineData("watch Alien tonight", 6)]
    public void Finds_ExactAndMisspelledTitles(string text, int expectedId)
        => Assert.Equal(expectedId, MovieTitleMatcher.FindIn(text, Catalog)?.Id);

    [Theory]
    [InlineData("project management basics")]                 // túl nagy eltérés
    [InlineData("I love the notebooks section")]              // a „notebooks" egy betűvel tér el — ez még találat lenne, ezért kizárva lent
    [InlineData("")]
    public void DoesNotMatch_UnrelatedText(string text)
    {
        var catalog = text.Contains("notebooks")
            ? Catalog.Where(m => m.Id != 2).ToList()          // a „Notebook" nélkül semmi nem illeszkedik
            : Catalog.Where(m => m.Id != 3).ToList();         // az „Up" rövid cím, csak önálló szóként egyezik
        Assert.Null(MovieTitleMatcher.FindIn(text, catalog));
    }

    [Fact]
    public void ShortTitles_AreNotFuzzyMatched()
        => Assert.Null(MovieTitleMatcher.FindIn("I love the upp button", [new CatalogMovie { Id = 3, Title = "Up" }]));
}

public class AgentServiceTests
{
    private readonly IServiceClients _services = Substitute.For<IServiceClients>();
    private readonly IGroqClient _groq = Substitute.For<IGroqClient>();

    public AgentServiceTests()
    {
        _groq.IsConfigured.Returns(true);
        _services.GetCatalogAsync().Returns(
        [
            new CatalogMovie { Id = 1, Title = "The Matrix", Price = 999, DiscountedPrice = 799, Categories = ["Action"] },
            new CatalogMovie { Id = 2, Title = "Inception", Price = 1299, Categories = ["Thriller"] }
        ]);
        _services.GetUserContextAsync(7).Returns(new UserOrderContext { PurchasedMovieIds = [1] });
        _services.GetEntitledMovieIdsAsync().Returns([1]);
    }

    private AgentService Create() => new(_services, _groq, new ConfigurationBuilder().Build(), NullLogger<AgentService>.Instance);

    private async Task<AgentChatResponse> RunTool(string tool, object args, string finalText = "Kész.")
    {
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.ToolCall(tool, args), Groq.Answer(finalText));
        return await Create().ProcessAsync("kérés", 7, "s1");
    }

    [Fact]
    public async Task AddToCart_FindsMovieAndReturnsCartAction()
    {
        _services.AddToCartAsync(2).Returns(true);

        var result = await RunTool("add_movie_to_cart", new { movie_title = "incep" });

        Assert.Equal("Kész.", result.Answer);
        Assert.Equal("agent", result.Source);
        Assert.Equal("cart_updated", result.Action!.Type);
        Assert.Equal("Inception", result.Action.Payload["movieTitle"]);
    }

    [Theory]
    [InlineData("add_movie_to_cart", "Titanic")]
    [InlineData("remove_movie_from_cart", "Titanic")]
    [InlineData("watch_movie", "Titanic")]
    [InlineData("start_watch_party", "Titanic")]
    [InlineData("add_movie_to_cart", "Inception")]
    [InlineData("remove_movie_from_cart", "Inception")]
    [InlineData("watch_movie", "Inception")]
    [InlineData("start_watch_party", "Inception")]
    [InlineData("search_movie", "Titanic")]
    [InlineData("unknown_tool", "x")]
    public async Task ToolsWithoutSuccess_ProduceNoAction(string tool, string title)
    {
        var result = await RunTool(tool, new { movie_title = title });

        Assert.Null(result.Action);
    }

    [Fact]
    public async Task RemoveFromCart_Watch_AndWatchParty_ForOwnedMovie()
    {
        _services.RemoveFromCartAsync(1).Returns(true);

        Assert.Equal("cart_updated", (await RunTool("remove_movie_from_cart", new { movie_title = "matrix" })).Action!.Type);
        Assert.Equal("/my-movies/1/watch", (await RunTool("watch_movie", new { movie_title = "matrix" })).Action!.Payload["path"]);
        Assert.Equal("/my-movies/1/watch-party", (await RunTool("start_watch_party", new { movie_title = "matrix" })).Action!.Payload["path"]);
    }

    [Fact]
    public async Task Watch_UsesCatalogEntitlements_NotOrders()
    {
        // A lejátszhatóságról a Catalog jogosultságai döntenek, nem a rendelések listája
        _services.GetEntitledMovieIdsAsync().Returns([1, 2]);
        Assert.Equal("/my-movies/2/watch", (await RunTool("watch_movie", new { movie_title = "inception" })).Action!.Payload["path"]);

        // Lemondott rendelés filmje: a rendelésben szerepel, de jogosultság már nincs rá
        _services.GetEntitledMovieIdsAsync().Returns([]);
        Assert.Null((await RunTool("watch_movie", new { movie_title = "matrix" })).Action);

        // A Catalog nem elérhető: nem ajánl fel lejátszást
        _services.GetEntitledMovieIdsAsync().Returns((HashSet<int>?)null);
        Assert.Null((await RunTool("start_watch_party", new { movie_title = "matrix" })).Action);
    }

    [Fact]
    public async Task Navigate_DefaultsToHome()
    {
        Assert.Equal("auctions", (await RunTool("navigate_to_page", new { page = "auctions" })).Action!.Payload["page"]);
        Assert.Equal("home", (await RunTool("navigate_to_page", new { })).Action!.Payload["page"]);
    }

    [Fact]
    public async Task UpdateDisplayName_HandlesSuccessAndErrors()
    {
        _services.UpdateDisplayNameAsync("TheOne").Returns((true, (string?)null));
        _services.UpdateDisplayNameAsync("Ghost").Returns((false, (string?)"User not found"));
        _services.UpdateDisplayNameAsync("bad name").Returns((false, (string?)"invalid"));

        Assert.Equal("profile_updated", (await RunTool("update_display_name", new { new_name = "TheOne" })).Action!.Type);
        Assert.Null((await RunTool("update_display_name", new { new_name = "Ghost" })).Action);
        Assert.Null((await RunTool("update_display_name", new { new_name = "bad name" })).Action);
        Assert.Null((await RunTool("update_display_name", new { new_name = " " })).Action);
    }

    [Fact]
    public async Task SearchMovie_FeedsResultsBackToModel()
    {
        await RunTool("search_movie", new { movie_title = "" });

        var lastRequest = JsonNode.Parse(JsonSerializer.Serialize(_groq.ReceivedCalls().Last().GetArguments()[0]))!;
        var toolResult = lastRequest["messages"]!.AsArray().Last()!["content"]!.GetValue<string>();
        Assert.Contains("The Matrix | 799 Ft (discounted from 999 Ft) | Categories: Action", toolResult);
        Assert.Contains("Inception | 1299 Ft", toolResult);
    }

    [Fact]
    public async Task BillingAddress_UpdatesExistingOrCreates_AndValidates()
    {
        _services.GetAddressesAsync().Returns([new AddressInfo { Id = 3 }], new List<AddressInfo>());

        Assert.Equal("cart", (await RunTool("set_billing_address", new { street = "Fő u. 1", city = "Bp", zip = "1111" })).Action!.Payload["page"]);
        await _services.Received(1).UpdateAddressAsync(3, "Fő u. 1", "Bp", "1111");

        await RunTool("set_billing_address", new { street = "Fő u. 1", city = "Bp", zip = "1111" });
        await _services.Received(1).CreateAddressAsync("Fő u. 1", "Bp", "1111");

        Assert.Null((await RunTool("set_billing_address", new { street = "", city = "Bp", zip = "1111" })).Action);
    }

    [Fact]
    public async Task PlainAnswer_WithoutToolCall_AndEmptyAnswerGetsDefaultText()
    {
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("Szia!"));
        Assert.Equal("Szia!", (await Create().ProcessAsync("szia", 7, "s1")).Answer);

        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer(""));
        Assert.StartsWith("Done!", (await Create().ProcessAsync("szia", 7, "s1")).Answer);

        _groq.SendAsync(Arg.Any<object>()).Returns(JsonNode.Parse("""{"choices":[{"finish_reason":"tool_calls","message":{"tool_calls":[]}}]}""")!);
        Assert.StartsWith("Done!", (await Create().ProcessAsync("szia", 7, "s1")).Answer);
    }

    [Fact]
    public async Task TruncatedAgentAnswer_EndsAtLastCompleteSentence()
    {
        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("Added Inception to your cart. You may also like", "length"));
        Assert.Equal("Added Inception to your cart.", (await Create().ProcessAsync("add inception", 7, "s1")).Answer);

        _groq.SendAsync(Arg.Any<object>()).Returns(Groq.Answer("Added Inception to your", "length"));
        Assert.StartsWith("Done!", (await Create().ProcessAsync("add inception", 7, "s1")).Answer);
    }

    [Fact]
    public async Task FailedToolGeneration_IsExecutedFromErrorBody()
    {
        var error = JsonSerializer.Serialize(new
        {
            error = new { code = "tool_use_failed", failed_generation = "<function=navigate_to_page{\"page\": \"orders\"}</function>" }
        });
        _groq.SendAsync(Arg.Any<object>()).Returns<JsonNode>(_ => throw new GroqApiException(error));

        var result = await Create().ProcessAsync("go to orders", 7, "s1");

        Assert.Equal("Navigating to orders.", result.Answer);
        Assert.Equal("orders", result.Action!.Payload["page"]);
    }

    [Theory]
    [InlineData("{\"error\":{\"code\":\"rate_limit\"}}")]
    [InlineData("{\"error\":{\"code\":\"tool_use_failed\",\"failed_generation\":\"nincs függvény\"}}")]
    [InlineData("{\"error\":{\"code\":\"tool_use_failed\",\"failed_generation\":\"<function=search_movie{nem json}\"}}")]
    [InlineData("nem json")]
    public async Task UnrecoverableModelErrors_AreRethrown(string body)
    {
        _groq.SendAsync(Arg.Any<object>()).Returns<JsonNode>(_ => throw new GroqApiException(body));

        await Assert.ThrowsAsync<Exception>(() => Create().ProcessAsync("x", 7, "s1"));
    }

    [Fact]
    public async Task NotConfigured_Throws()
    {
        _groq.IsConfigured.Returns(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create().ProcessAsync("x", 7, "s1"));
    }
}
