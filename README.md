# MovieWebShop

**Felhőalapú filmértékesítő és streaming platform mikroszervíz architektúrával és AI integrációval**

Diplomatervezési projekt — egy olyan webalkalmazás, amely egyszerre valósítja meg a hagyományos webáruház-funkcionalitást, az adaptív videóstreaminget, a valós idejű közösségi funkciókat és a mesterséges intelligencia alapú szolgáltatásokat. A felhasználók filmeket böngészhetnek és vásárolhatnak Stripe-on keresztül, a megvásárolt tartalmakat HLS-protokollal streamelhetik, valós idejű aukciókon licitálhatnak, szinkronizált Watch Party szobában nézhetnek együtt filmet, személyre szabott ajánlásokat kapnak, és egy agentic AI chatbottal léphetnek kapcsolatba, amely a nevükben műveleteket is végrehajt.

---

## Tartalom

- [Funkciók](#funkciók)
- [Architektúra](#architektúra)
- [Technológiai stack](#technológiai-stack)
- [Indítás](#indítás)
- [Konfiguráció](#konfiguráció)
- [Projektstruktúra](#projektstruktúra)
- [Adatmodell](#adatmodell)
- [Mikroszervíz architektúra](#mikroszervíz-architektúra)
- [PWA (telepíthető alkalmazás)](#pwa-telepíthető-alkalmazás)
- [Felhőalapú telepítés (Azure)](#felhőalapú-telepítés-azure)
- [Megfigyelés és terhelésteszt](#megfigyelés-és-terhelésteszt)
- [Továbbfejlesztési terv](#továbbfejlesztési-terv)

---

## Funkciók

### Webshop
- **Filmkatalógus** kategóriaszűréssel, ársávval, rendezéssel és lapozással
- **Elasticsearch-alapú keresés**: teljes szöveges `multi_match` keresés címre és leírásra, `prefix`-alapú autocomplete 350 ms debounce-szal
- **Bevásárlókosár** a kosárba helyezéskori ár rögzítésével (`PriceAtOrder`), így az árváltozás nem hat vissza a kosárra
- **Stripe fizetés** `PaymentIntent` API-val — a kártyaadatok soha nem érintik az alkalmazás szerverét (`PaymentElement`, PCI-DSS-kompatibilis)
- **Rendeléskezelés**: rendelés csak sikeres, ellenőrzött fizetés után jön létre (`Completed`); az admin lemondhatja (`Cancelled`), ekkor a filmhez a hozzáférés megszűnik
- **Értékelések** azoktól a felhasználóktól, akik megvásárolták az adott filmet
- **Soft-delete** a filmeken (`IsDeleted`, `DeletedAt`), hogy a korábbi rendelések hivatkozásai sértetlenek maradjanak

### Videóstreaming
- **HLS adaptív streaming**: az admin által feltöltött videót az `FFmpeg` több felbontásra (480p / 720p / 1080p) kódolja át, majd egy `master.m3u8` mesterlejátszási lista fogja össze a szinteket
- **Azure Blob Storage** tárolja a szegmenseket és a lejátszási listákat; a backend időkorlátos **SAS URL**-eket generál, és menet közben írja át a manifest hivatkozásait
- **HLS.js** kliensoldali lejátszó dinamikus minőségválasztóval — „Auto" módban a sávszélesség alapján vált, kézzel is rögzíthető felbontás
- **Lejátszási pozíció mentése** (`VideoProgress`): 30 másodpercenként, szüneteltetéskor és oldalelhagyáskor is (`keepalive` fetch), visszatéréskor „Folytatás" ajánlattal
- **Watch Party**: hatjegyű szobakód, SignalR-szinkronizált play/pause/seek, szerveroldali időbélyeg alapú **latenciakompenzáció**, beépített csevegőpanel, automatikus gazdaátadás, ha a host lecsatlakozik

### Valós idejű aukció
- **SignalR** (`AuctionHub`) csoportonkénti valós idejű licitfrissítés: ár, licitáló neve, hátralévő idő, licitlista — oldalfrissítés nélkül
- **Optimista konkurenciavezérlés** SQL Server `rowversion` mezővel; ütközés esetén a service háromszor újrapróbálja friss adatolvasással
- **Anti-sniping**: az utolsó 60 másodpercben leadott licit további 60 másodperccel hosszabbítja az aukciót
- **Automatikus állapotátmenetek** (`Pending → Active → Ended`) és Stripe-alapú kifizetés a nyertesnek a `/my-wins` oldalon

### AI szolgáltatások
- **Agentic chatbot** (`AgentService`): OpenAI-kompatibilis function calling a Groq API-n, nyolc eszközzel — `add_movie_to_cart`, `remove_movie_from_cart`, `search_movie`, `navigate_to_page`, `watch_movie`, `start_watch_party`, `update_display_name`, `set_billing_address`. Az agentic ciklus legfeljebb három iterációt tesz meg; a végrehajtott műveletek egy `AgentAction` payloadon keresztül azonnal tükröződnek a frontenden.
- **Kontextusalapú chat** (`ChatService`): háromrétegű rendszerkontextus — a felhasználó vásárlási előzményei, az ajánlórendszer aktuális kimenete, és a teljes filmkatalógus. A modell kizárólag a katalógusban létező filmeket ajánlhatja.
- **Munkamenet-kezelés**: `ConcurrentDictionary` alapú in-memory tárolás, sessionönként max. 20 üzenet, 30 perc inaktivitás után automatikus törlés
- **Hangalapú bevitel és felolvasás** a böngésző natív Web Speech API-jával (`SpeechRecognition` + `SpeechSynthesis`)
- **Ajánlórendszer** két párhuzamos algoritmussal: **kategóriaalapú szűrés** (kategória-átfedés + népszerűség szerinti rangsor, szöveges indoklással) és **kollaboratív szűrés** (a 20 legtöbb közös vásárlással rendelkező hasonló felhasználó alapján)

### Biztonság és hitelesítés
- **JWT** alapú állapotmentes hitelesítés; SignalR esetén a token query stringből (`access_token`) érkezik, mert a WebSocket nem tud HTTP-fejlécet küldeni
- **ASP.NET Core Identity** felhasználó- és szerepkörkezelés, három szerepkörrel: látogató / regisztrált felhasználó / adminisztrátor
- **Google OAuth 2.0** bejelentkezés
- **TOTP kétfaktoros hitelesítés** (RFC 6238): `otpauth://` URI-ból `qrcode.react` QR-kód, ellenőrzés az Identity `VerifyTwoFactorTokenAsync` metódusával
- **Authorization policy**-k (`RequireAdminRole`, `RequireUserRole`) minden védett végponton

### Adminisztrátori panel
Teljes CRUD a rendszer valamennyi entitásán: filmek (TMDB-ből importálható metaadatokkal), kategóriák, felhasználók, rendelések, értékelések, kosarak, címek, aukciók. Külön videófeltöltő oldal a transzkódolás állapotkövetésével.

---

## Architektúra

Háromrétegű (three-tier) webalkalmazás, ahol a rétegek között szigorú felelősségi határok húzódnak. A backenden belül az adatáramlás vertikálisan szervezett: **Controller → Service → EF Core → adatbázis**. A controllerek nem tartalmaznak üzleti logikát, csak validálnak, service-t hívnak és HTTP-választ állítanak össze; a teljes üzleti logika a service rétegben él, az AutoMapper pedig a domain modellek és a DTO-k között képez le.

```
┌──────────────────────────────────────────────────────────────────┐
│  React 19 SPA (Vite + Tailwind CSS 4 + shadcn/ui)     :3000      │
│  REST/JSON  ·  JWT Bearer  ·  SignalR WebSocket  ·  HLS.js       │
└───────────────┬──────────────────────────────┬───────────────────┘
                │ REST + SignalR               │ HLS (SAS URL)
┌───────────────▼──────────────────────────────┼───────────────────┐
│  ASP.NET Core 8 API                   :5000  │                   │
│  Controllers → Services → EF Core            │                   │
│  Hubs: /hubs/auction, /hubs/watchparty       │                   │
│  Hangfire (háttérfeladatok)  ·  FFmpeg       │                   │
└──┬──────────────┬───────────────┬────────────┼───────────────────┘
   │              │               │            │
┌──▼─────────┐ ┌──▼────────────┐ ┌▼─────────┐ ┌▼──────────────────┐
│ SQL Server │ │ Elasticsearch │ │  Groq    │ │ Azure Blob Storage│
│   :1433    │ │    :9200      │ │   API    │ │  (HLS szegmensek) │
└────────────┘ └───────────────┘ └──────────┘ └───────────────────┘
```

Néhány kiemelt tervezési döntés:

- **Elasticsearch-szinkronizáció EF Core interceptorral.** Az [ElasticsearchSyncInterceptor](MovieShop/MovieShop.Server/Data/Interceptors/ElasticsearchSyncInterceptor.cs) minden `SaveChanges`/`SaveChangesAsync` után átvizsgálja a `ChangeTracker`-t, és a módosított `Movie` entitásokat automatikusan indexeli vagy törli az indexből. A service réteg kódjában így egyetlen explicit indexelési hívás sincs.
- **Historikus ár rögzítése.** Az `OrderMovie` és `ShoppingCartMovie` közbenső entitások eltárolják a tranzakció pillanatában érvényes árat, így későbbi árváltozás nem írja felül a múltat.
- **Migrációk indításkor.** A backend startup során lefuttatja a `Database.MigrateAsync()`-et, majd beveti a szerepköröket és az admin felhasználót ([Program.cs:209-232](MovieShop/MovieShop.Server/Program.cs#L209-L232)) — nincs kézi migrációs lépés a telepítésben.
- **Egységes design system a frontenden.** A felület Tailwind CSS 4-re és shadcn/ui komponensekre épül (a korábbi Bootstrap sablon teljesen kivezetve). A színek CSS-változóként vannak definiálva ([index.css](MovieShop/movieshop.client/src/index.css)): az alapértelmezés sötét, „mozis" téma borostyán kiemelőszínnel, a navigációs sávban világos módra váltható (a választás `localStorage`-ben marad). Az újrahasznosítható építőelemek a [components/ui](MovieShop/movieshop.client/src/components/ui/) mappában vannak; az üzleti logika és az API-hívások a stílusváltás során nem változtak, így a frontend továbbra is mindkét backenddel (monolit és mikroszervíz) működik. A filmadatlap a `GET /api/Movie/{id}/tmdb` végpontról (mindkét backendben) tölti be a TMDB háttérképeit, galériáját, szereplőit és rendezőjét; a mozgásokat (belebegő címsor, poszterfal, 3D-s kártyadöntés, animált értékelési gyűrű, élő aukciók fénykerete) a Motion könyvtár és CSS keyframe-ek adják, a rendszer „csökkentett mozgás" beállítását tiszteletben tartva.
- **Streaming Azure Blob Storage-ból.** A videók az Azure Blob Storage-ban vannak, a böngésző időkorlátos SAS URL-eken közvetlenül onnan tölti le a szegmenseket. A monolit stackben ezen felül fut egy korábbi fázisból maradt nginx konténer `secure_link` modullal ([nginx-streaming/nginx.conf](MovieShop/nginx-streaming/nginx.conf)), de a lejátszás azt sem használja; a mikroszervizes stackből ki lett véve.

---

## Technológiai stack

| Réteg | Technológia |
|---|---|
| **Frontend** | React 19, Vite 6, React Router 7, Tailwind CSS 4, shadcn/ui (Radix UI primitívek), Motion (animációk) |
| **Média / valós idő** | HLS.js, `@microsoft/signalr`, Web Speech API |
| **Fizetés / UI kiegészítők** | `@stripe/react-stripe-js`, Sonner (toast), lucide-react ikonok, `qrcode.react` |
| **Backend** | ASP.NET Core 10 (LTS) a mikroszervizekben (a kiindulási monolit ASP.NET Core 8), C#, Entity Framework Core 10, AutoMapper, Hangfire |
| **Hitelesítés** | ASP.NET Core Identity, JWT, Google OAuth 2.0, TOTP (RFC 6238) |
| **Adatbázis** | Microsoft SQL Server 2022 (Code First migrációk) |
| **Keresés** | Elasticsearch 7.17 + NEST kliens |
| **Média** | FFmpeg, HLS (RFC 8216), Azure Blob Storage |
| **Külső API-k** | Stripe, Groq (`openai/gpt-oss-20b` és `gpt-oss-120b`), TMDB |
| **Infrastruktúra** | Docker, docker-compose, nginx |
| **Megfigyelés** | `prometheus-net`, Prometheus, Grafana, k6 (terhelésteszt) |
| **Dokumentáció** | Swagger / Swashbuckle (OpenAPI) |

---

## Indítás

### Előfeltételek

- Docker Desktop *(a teljes stackhez)*
- .NET 10 SDK és Node.js 20+ *(lokális fejlesztéshez)*

### A) Teljes stack Docker Composeval — ajánlott

A [MovieShop/](MovieShop/) mappából:

```bash
docker-compose up -d --build
```

Öt konténer indul: `movieshop-db`, `movieshop-backend`, `movieshop-frontend`, `movieshop-elasticsearch`, `movieshop-streaming`. A backend induláskor automatikusan lefuttatja a migrációkat és beveti az admin felhasználót.

| Szolgáltatás | URL |
|---|---|
| Frontend | http://localhost:3000 |
| Backend API + Swagger | http://localhost:5000/swagger |
| Hangfire dashboard | http://localhost:5000/hangfire |
| Elasticsearch | http://localhost:9200 |
| SQL Server | `localhost:1433` |
| Streaming (nginx) | http://localhost:8080 |

Hasznos parancsok:

```bash
docker-compose logs -f backend       # logok követése
docker-compose up -d --build backend # újraépítés kódmódosítás után
docker-compose down                  # leállítás (az adatok megmaradnak)
docker-compose down -v               # leállítás a volume-ok törlésével
```

> A konténerekben nincs hot reload — kódmódosítás után újra kell építeni az érintett service-t, vagy váltani a lokális fejlesztői módra.

### B) Lokális fejlesztői mód (hot reload)

Két terminál szükséges.

**Backend** — a [MovieShop/MovieShop.Server/](MovieShop/MovieShop.Server/) mappából:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --urls "http://localhost:5000"
```

Fontos, hogy az 5000-es porton fusson, mert a frontend alapértelmezetten oda irányítja az API-hívásokat. Az adatbázis ilyenkor LocalDB (`(localdb)\MSSQLLocalDB`), a migrációk itt is automatikusan lefutnak.

**Frontend** — a [MovieShop/movieshop.client/](MovieShop/movieshop.client/) mappából:

```bash
npm install     # csak az első alkalommal
npm run dev
```

A Vite dev szerver a https://localhost:5173 címen indul (a tanúsítványt a `vite.config.js` generálja `dotnet dev-certs`-szel) — a backend CORS-konfigurációja pontosan ezt az origint engedélyezi.

A kereséshez az Elasticsearch is kell; önmagában felhúzható: `docker-compose up -d elasticsearch`.

---

## Konfiguráció

A backend beállításai [appsettings.json](MovieShop/MovieShop.Server/appsettings.json)-ből, konténerben pedig környezeti változókból (`Section__Key` formában) érkeznek. A Compose a [MovieShop/](MovieShop/) mappában lévő `.env` fájlból olvassa a titkokat.

| Kulcs | Szerep |
|---|---|
| `ConnectionStrings__DefaultConnection` | SQL Server kapcsolati sztring |
| `Jwt__Key` / `Jwt__Issuer` / `Jwt__Audience` / `Jwt__ExpiryInDays` | JWT token generálás és validáció |
| `Authentication__Google__ClientId` / `__ClientSecret` | Google OAuth |
| `Stripe__SecretKey` / `Stripe__PublishableKey` | fizetési integráció |
| `Groq__ApiKey` | AI chatbot és agent |
| `InternalApi__Key` | mikroszervizek: a szolgáltatások közötti `/api/internal` végpontok közös kulcsa (`X-Internal-Key` fejléc); a felhőben `internal-api-key` titokként, mind az öt szolgáltatásban ugyanazzal az értékkel |
| `TmdbApi__ApiKey` | filmmetaadatok importja |
| `AzureBlob__ConnectionString` / `__ContainerName` | videótárolás |
| `Elasticsearch__Url` | keresőmotor |
| `Streaming__BaseUrl` | az nginx streaming szolgáltatás címe |
| `CORS__AllowedOrigins` | engedélyezett frontend originek (vesszővel elválasztva) |
| `WebPush__PublicKey` / `__PrivateKey` / `__Subject` | VAPID kulcsok a push értesítésekhez (`.env`: `VAPID_PUBLIC_KEY`, `VAPID_PRIVATE_KEY`, `VAPID_SUBJECT`) |

A frontend a `VITE_API_URL` változót olvassa ([src/config/api.js](MovieShop/movieshop.client/src/config/api.js)), fallbackként `http://localhost:5000`-t használ.

> ⚠️ A repóban jelenleg fejlesztői kulcsok vannak verziókövetve az `appsettings.json`-ban. Éles környezet előtt ezeket ki kell emelni környezeti változókba vagy secret managerbe, és rotálni kell őket.

---

## Projektstruktúra

```
MovieWebShop/
├── MovieShop/
│   ├── MovieShop.Server/            # ASP.NET Core 8 REST API
│   │   ├── Controllers/             # 17 controller (Movie, Auction, Chat, Payment, ...)
│   │   ├── Services/
│   │   │   ├── Interfaces/          # service szerződések
│   │   │   └── Implementations/     # üzleti logika (Chat, Agent, Auction, Transcoding, ...)
│   │   ├── Models/                  # domain entitások
│   │   ├── DTOs/                    # adatátviteli objektumok
│   │   ├── Data/
│   │   │   ├── AppDbContext.cs
│   │   │   └── Interceptors/        # ElasticsearchSyncInterceptor
│   │   ├── Hubs/                    # AuctionHub, WatchPartyHub
│   │   ├── Migrations/              # EF Core Code First migrációk
│   │   └── Program.cs               # DI, middleware, migrációk, seed
│   ├── movieshop.client/            # React 19 SPA
│   │   └── src/
│   │       ├── pages/               # Home, MovieDetails, Cart, Auctions, WatchParty, Admin*, ...
│   │       ├── components/          # Chatbot, MovieCard, StripeCheckout, PrivateRoute, ...
│   │       ├── contexts/            # AuthContext
│   │       └── config/              # API base URL
│   ├── nginx-streaming/             # nginx secure_link streaming konténer (csak a monolit stack)
│   ├── movie-files/                 # videófájlok (volume mount, csak a monolit stack)
│   ├── monitoring/                  # Prometheus, Grafana provisioning, k6 szkriptek
│   └── docker-compose.yml
└── docs_*.md                        # diplomaterv fejezetei
```

### Kliensoldali útvonalak

| Nyilvános | Bejelentkezve | Admin |
|---|---|---|
| `/`, `/about` | `/cart`, `/orders`, `/profile` | `/admin/movies` (+ add / edit / categories / video) |
| `/movies/:id` | `/my-movies`, `/my-movies/:id/watch` | `/admin/categories`, `/admin/users` |
| `/auctions`, `/auctions/:id` | `/my-movies/:id/watch-party` | `/admin/orders`, `/admin/orders/:id` |
| `/login`, `/register` | `/my-wins`, `/recommendations` | `/admin/reviews`, `/admin/carts` |
| | `/profile/2fa` | `/admin/addresses`, `/admin/auctions` |

---

## Adatmodell

A `MovieWebShopDB` adatbázis EF Core Code First migrációkkal épül. A fontosabb entitások:

| Entitás | Szerep |
|---|---|
| `User` | `IdentityUser<int>` leszármazott; címek, rendelések, kosár, értékelések navigációval |
| `Movie` | cím, leírás, `Price` + opcionális `DiscountedPrice`, `VideoFileName`, soft-delete mezők, audit időbélyegek |
| `Category` | M:N kapcsolat a filmekkel (`MovieCategories` kapcsolótábla) |
| `Order` / `OrderMovie` | rendelés `OrderStatus`-szal; a tétel rögzíti a `PriceAtOrder` historikus árat |
| `ShoppingCart` / `ShoppingCartMovie` | felhasználónként egy aktív kosár, kosárba helyezéskori árral |
| `Review` | filmértékelés szöveges tartalommal és audit mezőkkel |
| `Address` | szállítási és számlázási címként egyaránt hivatkozható |
| `Auction` / `Bid` | filmhez köthető vagy önálló tárgy; `RowVersion` optimista zároláshoz, `IsPaid` a kifizetéshez |
| `VideoProgress` | felhasználó–film páronként a lejátszási pozíció másodpercben |
| `ConversationHistory` / `ConversationMessage` | **nem adatbázis-entitások** — a chatbot munkamenetei memóriában élnek |

---

## Mikroszervíz architektúra

A monolit backend szét van bontva **öt önállóan deployolható szolgáltatásra** egy Ocelot API gateway mögött, RabbitMQ-alapú eseményvezérelt kommunikációval. A kód a [MovieShop/services/](MovieShop/services/) mappában él, a részletes leírás pedig itt: **[MICROSERVICES.md](MovieShop/MICROSERVICES.md)**.

| Service | Port | Felelősség |
|---|---|---|
| **Frontend** | **3001** | ugyanaz a React kliens, a gatewayre mutatva |
| API Gateway (Ocelot) | 5200 | egyetlen belépési pont, útválasztás, CORS |
| User | 5201 | Identity, JWT-kibocsátás, Google OAuth, 2FA, címek |
| Catalog | 5202 | filmek, kategóriák, értékelések, Elasticsearch, HLS streaming |
| Order | 5203 | kosár, rendelés, Stripe, ajánlórendszer |
| Auction | 5204 | aukciók, licitek, SignalR hub |
| Chat | 5205 | Groq chatbot (gpt-oss), agentic eszközhívás |
| Prometheus | 9090 | metrikagyűjtés a hat service-től |
| Grafana | 3002 | metrikák megjelenítése (bejelentkezés nélkül) |

```bash
# A MovieShop/ mappából
docker compose -f docker-compose.microservices.yml up -d --build
```

Minden port el van tolva a monolit stackhez képest, tehát **a kettő egyszerre futtatható** — a monolit a dolgozat kiindulási állapotát dokumentálja, a mikroszervíz változat pedig az átalakítás eredményét. Számszerű összehasonlító mérés a kettő között szándékosan nem készül.

A szétbontás kulcsa az eseményvezérelt adatreplikáció: a Catalog `MovieChanged` eseményt publikál, amiből az Order `MovieSnapshot` táblát tart karban — így az ajánlórendszer kollaboratív szűrése lokális join maradt. Visszafelé az Order `OrderCompleted`-et publikál, amiből a Catalog `Entitlements` projekciót épít, így a streaming jogosultság-ellenőrzése sem hálózati hívás.

> A monolit `MovieShop.Server` **változatlanul megmarad és működik** — nem lett kivezetve.

---

## PWA (telepíthető alkalmazás)

A frontend Progressive Web App ([vite-plugin-pwa](https://vite-pwa-org.netlify.app/), Workbox): telefonon és asztali Chrome-ban „Hozzáadás a kezdőképernyőhöz" / „Telepítés" funkcióval saját ikonnal, böngészősáv nélkül indul.

- **Előtöltött alkalmazásváz** — a Service Worker telepítéskor letölti a HTML/JS/CSS-t és az ikonokat, így az alkalmazás hálózat nélkül is elindul; offline állapotban sáv jelzi, a szerveres tartalmak helyén „You are offline" állapot jelenik meg.
- **Futásidejű cache** — TMDB-képek (CacheFirst, 30 nap), egyéb képek és a Google Fonts.
- **Szándékosan nincs cache-elve** — az `/api/*` hívások (felhasználói adatok: kosár, rendelések), a `/hubs/*` SignalR kapcsolatok és a videóstream (HLS szegmensek, lejáró Azure SAS URL-ek).
- **Frissítés** — új verziónál toast jelenik meg („A new version is available" → *Update*); a felhasználó dönt az újratöltésről.
- Az [nginx.conf](MovieShop/movieshop.client/nginx.conf) a `sw.js`-t és a manifestet `no-cache` fejléccel, a hash-elt `/assets/*` fájlokat egy évre cache-elve szolgálja ki.
- **Push értesítések** — új film felvételekor minden feliratkozott eszköz értesítést kap, akkor is, ha az app nincs nyitva. Bekapcsolás: *Profile → Notifications*.
  - A saját Service Worker a [src/sw.js](MovieShop/movieshop.client/src/sw.js) (`injectManifest` mód).
  - A küldés RFC 8291/8292 szerinti (`aes128gcm` + VAPID) a `Lib.Net.Http.WebPush` csomaggal.
  - Monolit: Hangfire háttérfeladat indítja. Mikroszervíz: a User Service `MovieChangedConsumer`-e (`IsNew` jelzésű esemény a Catalog Service-től).
  - Végpontok: `GET /api/Push/vapid-public-key`, `POST /api/Push/subscribe`, `/unsubscribe`, `/test`.
  - iOS/iPadOS-en csak 16.4-től, kezdőképernyőre telepített PWA-ból működik.

A Service Worker csak **HTTPS-en vagy `localhost`-on** működik. Felhőbe telepítés nélkül telefonon USB-kábellel próbálható ki (Android, fejlesztői mód + USB-hibakeresés bekapcsolva):

```bash
adb reverse tcp:3000 tcp:3000   # frontend (monolit)
adb reverse tcp:5000 tcp:5000   # backend API
# mikroszervíz változathoz: adb reverse tcp:3001 tcp:3001 && adb reverse tcp:5200 tcp:5200
```

Ezután a telefon Chrome-jában a `http://localhost:3000` cím nyitható meg és telepíthető — a telefon a gépet `localhost`-ként látja, így a Service Worker, az API-cím, a CORS és a Google-bejelentkezés módosítás nélkül működik.

---

## Felhőalapú telepítés (Azure)

A **mikroszervíz változat** publikus HTTPS-címen fut az Azure-ban (France Central). A monolit szándékosan lokális maradt: a dolgozat kiindulási állapotát dokumentálja, felhőbe telepítve csak duplázná a költséget.

| | Cím |
|---|---|
| Frontend | https://frontend.gentlefield-3367b248.francecentral.azurecontainerapps.io |
| API (gateway) | https://gateway.gentlefield-3367b248.francecentral.azurecontainerapps.io |

**Mi hol fut:** a hat .NET service és a frontend Container Appsben; a négy adatbázis Azure SQL **ingyenes szinten** (serverless, automatikus szüneteltetéssel); az üzenetsor Service Bus (a RabbitMQ helyett); a konténerképek Container Registryben; a videók a meglévő Blob Storage fiókban.

**Két szándékos eltérés a tervtől:**

- **A frontend nem Static Web Apps, hanem Container App.** Az előfizetés házirendje csak öt európai régiót enged, a Static Web Apps viszont egyikben sem érhető el — a kettőnek nincs közös eleme. A meglévő nginx-es kép viszont változtatás nélkül működik, és HTTPS-t is kapunk, ami a PWA-hoz kell.
- **A keresés a felhőben SQL-alapú** (`Search__Provider=sql`), mert az Azure-ban nincs olcsó menedzselt Elasticsearch. Vállalt korlát: felhőben nincs elgépelés-tűrés. Lokálisan marad az Elasticsearch.

**Skálázás:** a push értesítéseket küldő User Service folyamatosan fut, minden más nullára skálázódik. Költség: nagyjából **20–21 USD/hó**.

Mért válaszidők: meleg rendszeren **0,3 s**; 7 perc tétlenség után (csak a konténer indul újra) **1,0 s**; szünetelő adatbázis ébresztésekor **17,4 s**. Az adatbázisok az ingyenes szinten 60 perc tétlenség után alszanak el, és ezt az értéket az Azure nem engedi átállítani. Bemutató előtt érdemes 5–10 perccel megnyitni az oldalt.

**Videófeltöltés a felhős példányba:** a feltöltés önmagában működik (a kérés felébreszti a service-t), de a **transzkódolás háttérfeladat**, ami csak futó példányban dolgozik — nullára skálázott service mellett félbemarad. Ezért a feltöltés idejére érdemes „ablakot" nyitni, utána visszaállítani:

```bash
# Feltöltés előtt: állandó példány és több erőforrás
az containerapp update -n catalogservice -g movieshop-cloud-rg \
  --min-replicas 1 --max-replicas 1 --cpu 1.0 --memory 2.0Gi

# Amikor a transzkódolás elkészült (megjelenik a <id>_master.m3u8 a blobban):
az containerapp update -n catalogservice -g movieshop-cloud-rg \
  --min-replicas 0 --max-replicas 1 --cpu 0.25 --memory 0.5Gi
```

> A `max-replicas 1` nem véletlen: a Watch Party SignalR hubja is ebben a service-ben fut, és több példányon szétcsúszna. Ugyanezért fut legfeljebb egy példányban az Auction Service (licit-hub) és a Chat Service (a beszélgetési előzmények a példány memóriájában vannak).

**Automatikus kitelepítés (CD).** A [.github/workflows/cd.yml](.github/workflows/cd.yml) akkor indul, ha a CI a `main` ágon zöld lett:

1. **Változásfigyelés** — minden Container App image-címkéje az a commit-SHA, amelyből épült; ehhez képest nézi a workflow, melyik szolgáltatás kódja változott. A `Contracts` vagy a `ServiceDefaults` változása mind a hat backend-szolgáltatást érinti.
2. **Build az ACR-ben** (`az acr build`) a megváltozott szolgáltatásokra, `<commit-SHA>` címkével; a frontend a felhős gateway címét build-argumentumként kapja.
3. **Kitelepítés** (`az containerapp update --image`), majd várakozás, amíg az új revízió kész.
4. **Füstteszt**: minden szolgáltatás felébresztése, utána a Playwright API-tesztek a felhős gateway ellen.

Az Azure-ba a GitHub OIDC-vel, tárolt jelszó nélkül jelentkezik be (`movieshop-github-cd` alkalmazásregisztráció, `Contributor` csak a `movieshop-cloud-rg`-n). Kézzel is indítható (Actions → CD → Run workflow, opcionálisan minden szolgáltatás újraépítésével). Visszaállítás egy korábbi image-re: Actions → **Rollback** (szolgáltatás + címke). Részletes leírás: [MovieShop/CICD.md](MovieShop/CICD.md).

| GitHub secret | Tartalom |
|---|---|
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | az alkalmazásregisztráció, a bérlő és az előfizetés azonosítója |
| `E2E_ADMIN_EMAIL`, `E2E_ADMIN_PASSWORD` | a felhős admin fiók a füstteszthez |

**Kézi újratelepítés** (egyetlen service frissítése, CD nélkül):

```bash
# A services/ mappából — a kép a felhőben épül, nem kell helyben Docker
az acr build -r movieshopacr -t movieshop/catalogservice:v3 -f MovieShop.CatalogService/Dockerfile .
az containerapp update -n catalogservice -g movieshop-cloud-rg \
  --image movieshopacr.azurecr.io/movieshop/catalogservice:v3
```

> A környezeti változó módosítása önmagában **nem** cseréli le a futó példányt ebben a környezettípusban — ilyenkor új képcímkére kell állítani az alkalmazást.

**Teljes törlés** (a videókat tartalmazó `movieshop-rg` nem érintett):

```bash
az group delete -n movieshop-cloud-rg --yes
```

---

## Megfigyelés és terhelésteszt

A **mikroszervíz stackhez** tartozik, és **lokálisan** fut — a felhős példány nullára skálázódik, ott a mérés a hidegindulást mutatná, nem a rendszert.

Minden .NET service a `prometheus-net` csomaggal `/metrics` végponton adja a válaszidőt, kérésszámot, hibakódokat, valamint a processzor- és memóriahasználatot. A bekötés a közös `ServiceDefaults` projektben van (`MapMovieShopMetrics`), így service-enként egyetlen sor; a gatewayen middleware-ként, mert az Ocelot elnyelné a végpont-alapú útvonalat. A Prometheus 10 másodpercenként gyűjt, a Grafana dashboard (`monitoring/grafana/provisioning/`) automatikusan betöltődik.

> **Miért `prometheus-net` és nem OpenTelemetry:** az OpenTelemetry Prometheus-exportere máig csak előzetes (beta) kiadásban létezik, a projekt viszont mindenhol stabil verziókat rögzít.

```bash
# A MovieShop/ mappából
docker compose -f docker-compose.microservices.yml up -d
# Prometheus: http://localhost:9090   Grafana: http://localhost:3002

# Terhelésteszt a stack belső hálózatán (a monitoring/k6 mappából)
docker run --rm -i --network movieshop-ms_movieshop-ms-network \
  -e BASE=http://gateway:8080 -e VUS=30 grafana/k6 run - < browse-and-buy.js
```

A [k6 forgatókönyv](MovieShop/monitoring/k6/browse-and-buy.js) azt csinálja, amit egy valódi felhasználó: főoldal, kategóriaszűrés, értékelések, keresés, aukciók, kosár — a lépések között gondolkodási idővel. **30 párhuzamos felhasználó, 5 perc** (1 perc felfutás, 3 perc tartás, 1 perc leállás), 705 teljes látogatás (.NET 10):

| Kérések | Válaszidő átlag | p95 | p99 | Hibaarány |
|---|---|---|---|---|
| 4936 db (16,4 /mp, csúcson 26,3) | 28 ms | 80 ms | 150 ms | **0,00%** |

Service-enkénti bontásban:

| Service | p95 | átlag | kérés/mp | processzor | memória |
|---|---|---|---|---|---|
| gateway | 0,105 s | 27 ms | 19,6 | 0,065 mag | 152 MiB |
| catalogservice | 0,109 s | 31 ms | 14,4 | 0,101 mag | 279 MiB |
| auctionservice | 0,021 s | 9 ms | 2,8 | 0,028 mag | 217 MiB |
| orderservice | 0,015 s | 7 ms | 2,8 | 0,025 mag | 221 MiB |

Épp ezért a bontásért érdemes a megfigyelés:

- **A gateway útválasztása nem kerül érzékelhető késleltetésbe** — 53 ms a gateway átlaga, 46 ms a katalógusé, a p95-ben pedig nincs mérhető különbség.
- **A gateway kérésszáma a mögöttes service-ek összege** (15,7 ≈ 11,0 + 2,1 + 2,1), tehát az útválasztás nem duplikál.
- **A katalógus a forró pont** (a forgalom 70%-a, a legnagyobb CPU és memória) — és épp ez van egy példányra korlátozva a SignalR miatt; a mérés így számszerűen alátámasztja, miért a Redis backplane a következő lépés.
- **Bemelegedés:** az első 20 másodpercben 2,87 s a p95, negyven másodperc alatt beáll 0,12 s-ra.

**Vállalt korlátok:** konténerszintű mérés nincs (a cAdvisor Docker Desktop for Windows alatt csak a gazdagép összesített adatát adja vissza, ezért kikerült); a k6 ugyanazon a gépen fut, mint a mért rendszer, ezért 30 virtuális felhasználóval mérünk, nem 500-zal; az EF Core lekérdezések ideje és a streaming sávszélessége nincs külön műszerezve; a töréspont nincs meghatározva. A mért számok erre a gépre és erre a terhelési profilra érvényesek.

A teljes fejezetleírás — eszközválasztás és indoklás, PromQL-lekérdezések, módszertan, a mérés során talált hibák — itt: **[MONITORING.md](MovieShop/MONITORING.md)**.

---

## Továbbfejlesztési terv

A következő félévre tervezett irányok:

- **Redis backplane** — a SignalR hubok és a chatbot munkamenetei jelenleg memóriában élnek, ezért a service-ek egyetlen példányra korlátozottak
- **Redis cache** a gyakran lekérdezett adatokra (népszerű filmek, kategóriák, chatbot kontextus)
- **TMDB-válaszok gyorsítótárazása** — a `GET /api/Movie/{id}` végpont minden egyes kérésnél szinkron TMDB-hívást csinál, cache nélkül; a pontszám és a megjelenési dátum naponta egyszeri frissítése is elég lenne
- **Adatbázis-szintű metrikák** — jelenleg a service teljes válaszideje látszik, az EF Core lekérdezések ideje nem különül el (lásd [Megfigyelés és terhelésteszt](#megfigyelés-és-terhelésteszt))

---

## Szerző

**Rába Tamás** — mérnökinformatikus MSc, diplomatervezés, 2025/26.
