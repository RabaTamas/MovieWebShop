using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MovieShop.CatalogService.Models;
using MovieShop.CatalogService.Services;

namespace MovieShop.CatalogService.Data.Interceptors;

/// <summary>
/// EF Core interceptor, amely minden sikeres SaveChanges után szinkronizálja a
/// megváltozott filmeket az Elasticsearch indexszel.
///
/// Ez a monolitból változtatás nélkül átvehető darab — épp azért, mert kizárólag a
/// Catalog saját adatára épül. Ha az Elasticsearch a service-határon kívülre került
/// volna, ez az interceptor nem működhetne így.
/// </summary>
public class ElasticsearchSyncInterceptor : SaveChangesInterceptor
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ElasticsearchSyncInterceptor> _logger;

    public ElasticsearchSyncInterceptor(
        IServiceScopeFactory scopeFactory,
        ILogger<ElasticsearchSyncInterceptor> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    // A SavedChanges idején az EF már elfogadta a változásokat (minden entitás Unchanged),
    // ezért a megváltozott filmeket a mentés ELŐTT kell rögzíteni.
    private readonly ConditionalWeakTable<DbContext, PendingChanges> _pending = new();

    private static readonly EntityState[] ChangedStates =
        [EntityState.Added, EntityState.Modified, EntityState.Deleted];

    /// <summary>
    /// A mentés előtt rögzített változások. Az indexelt dokumentum nemcsak a Movie
    /// sorából áll: a kategórianevek és az értékelések száma is benne van. Ezért egy
    /// film akkor is újraindexelendő, ha csak egy értékelése, egy kategória-hozzárendelése
    /// vagy egy kategóriájának a neve változott — ezeknél a Movie entitás Unchanged marad.
    /// Az entitásokra mutató hivatkozásokat tároljuk, és az azonosítókat csak a mentés
    /// után olvassuk ki, mert az új sorok kulcsa addig ideiglenes.
    /// </summary>
    private sealed record PendingChanges(
        List<(Movie Movie, bool Removed)> Movies,
        List<Review> Reviews,
        List<IDictionary<string, object>> CategoryLinks,
        List<Category> Categories);

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
        {
            var tracker = context.ChangeTracker;

            var pending = new PendingChanges(
                tracker.Entries<Movie>()
                    .Where(e => ChangedStates.Contains(e.State))
                    .Select(e => (e.Entity, e.State == EntityState.Deleted))
                    .ToList(),
                tracker.Entries<Review>()
                    .Where(e => ChangedStates.Contains(e.State))
                    .Select(e => e.Entity)
                    .ToList(),
                // A film–kategória kapcsolótábla (MovieCategory) EF-oldalon egy
                // Dictionary<string, object> típusú entitás
                tracker.Entries<Dictionary<string, object>>()
                    .Where(e => e.Metadata.Name == "MovieCategory"
                                && e.State is EntityState.Added or EntityState.Deleted)
                    .Select(e => (IDictionary<string, object>)e.Entity)
                    .ToList(),
                tracker.Entries<Category>()
                    .Where(e => e.State == EntityState.Modified)
                    .Select(e => e.Entity)
                    .ToList());

            _pending.AddOrUpdate(context, pending);
        }

        return ValueTask.FromResult(result);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
            _pending.Remove(context);

        return Task.CompletedTask;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        var context = eventData.Context;
        if (context == null || !_pending.TryGetValue(context, out var pending))
            return ValueTask.FromResult(result);

        _pending.Remove(context);

        // Az új sorok azonosítója csak a mentés után ismert, ezért itt olvassuk ki
        var deletedIds = pending.Movies
            .Where(p => p.Removed || p.Movie.IsDeleted)
            .Select(p => p.Movie.Id)
            .ToHashSet();

        var reindexIds = pending.Movies.Select(p => p.Movie.Id)
            .Concat(pending.Reviews.Select(r => r.MovieId))
            .Concat(pending.CategoryLinks
                .Where(l => l.TryGetValue("MovieId", out var id) && id is int)
                .Select(l => (int)l["MovieId"]))
            .Where(id => id > 0 && !deletedIds.Contains(id))
            .ToHashSet();

        var renamedCategoryIds = pending.Categories.Select(c => c.Id).ToList();

        if (deletedIds.Count == 0 && reindexIds.Count == 0 && renamedCategoryIds.Count == 0)
            return ValueTask.FromResult(result);

        // Külön scope, mert az eredeti DbContext a hívás után felszabadulhat.
        // Az indexelés szándékosan nem blokkolja a válaszadást: ha az Elasticsearch
        // lassú vagy nem elérhető, attól a mentés már sikeres.
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var es = scope.ServiceProvider.GetRequiredService<IElasticsearchService>();
                var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

                foreach (var id in deletedIds)
                    await es.DeleteMovieFromIndexAsync(id);

                // Átnevezett kategória: minden filmje új kategórianevet kap az indexben
                if (renamedCategoryIds.Count > 0)
                {
                    var affected = await db.Movies
                        .Where(m => m.Categories.Any(c => renamedCategoryIds.Contains(c.Id)))
                        .Select(m => m.Id)
                        .ToListAsync(CancellationToken.None);
                    reindexIds.UnionWith(affected.Where(id => !deletedIds.Contains(id)));
                }

                foreach (var id in reindexIds)
                {
                    var movie = await db.Movies
                        .Include(m => m.Categories)
                        .Include(m => m.Reviews)
                        .AsNoTracking()
                        .FirstOrDefaultAsync(m => m.Id == id, CancellationToken.None);

                    if (movie != null)
                        await es.IndexMovieAsync(movie);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Az Elasticsearch szinkronizáció sikertelen");
            }
        }, CancellationToken.None);

        return ValueTask.FromResult(result);
    }
}
