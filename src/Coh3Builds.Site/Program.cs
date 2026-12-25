using System.Threading.RateLimiting;
using Coh3Builds.Site;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

// Build site: a public page to browse, customize and share build orders, with the voice alarm running in
// the visitor's browser. Accounts (login) publish builds. Locally it listens on 127.0.0.1 (see
// appsettings.json) with SQLite; hosted (coh3builds.com) it reads a catalog file and
// keeps everything in Firestore. See CLAUDE.md.

// `--export-catalog <file> [--portraits <folder>]`: write the catalog the hosted site loads (and, with
// --portraits, the portrait PNGs from the installed game), then exit (run at publish time).
if (args is ["--export-catalog", _] or ["--export-catalog", _, "--portraits", _])
{
    using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true));
    await SiteCatalog.ExportAsync(args[1], args.Length == 4 ? args[3] : null, loggers.CreateLogger("export"), CancellationToken.None);
    return;
}

var builder = WebApplication.CreateBuilder(args);

var databasePath = builder.Configuration["Site:DatabasePath"] is { Length: > 0 } configuredDb
    ? configuredDb
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "coh3-scout", "build-site.db");
var baseBuildsFolder = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath,
    builder.Configuration["Site:BaseBuildsFolder"] ?? Path.Combine("..", "..", "alarm-builds")));

var likeKey = StoreKeys.ParseLikeKey(builder.Configuration["Site:LikeKey"]);
builder.Services.AddSingleton<SiteCatalog>();
if (string.Equals(builder.Configuration["Site:Store"], "firestore", StringComparison.OrdinalIgnoreCase))
{
    // Hosted on Google Cloud Run: Firestore (native mode). The project comes from Site:FirestoreProject, or
    // from the environment when empty; FIRESTORE_EMULATOR_HOST points it to the local emulator instead.
    var key = likeKey ?? throw new InvalidOperationException("Site:Store is 'firestore' but Site:LikeKey is not set.");
    var project = builder.Configuration["Site:FirestoreProject"] is { Length: > 0 } p ? p : null;
    builder.Services.AddSingleton(_ => new Google.Cloud.Firestore.FirestoreDbBuilder
    {
        ProjectId = project,
        EmulatorDetection = Google.Api.Gax.EmulatorDetection.EmulatorOrProduction,
    }.Build());
    builder.Services.AddSingleton<IBuildStore>(s => new FirestoreBuildStore(s.GetRequiredService<Google.Cloud.Firestore.FirestoreDb>(), key));
    builder.Services.AddSingleton<IDocumentStore>(s => new FirestoreDocumentStore(s.GetRequiredService<Google.Cloud.Firestore.FirestoreDb>()));
}
else
{
    builder.Services.AddSingleton<IBuildStore>(new BuildStore(databasePath, likeKey));
    builder.Services.AddSingleton<IDocumentStore>(new SqliteDocumentStore(databasePath));
}
if (builder.Configuration.GetValue("Site:BehindProxy", false))
{
    // Behind the Cloud Run front end: the visitor's address is the last X-Forwarded-For entry the
    // proxy appended (entries the visitor wrote themselves come before it and are ignored).
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = 1;
        o.KnownNetworks.Clear();
        o.KnownProxies.Clear();
    });
}
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull);
// Account emails (confirmation, password reset): through Resend when Email:ResendApiKey is set, else only logged. Links
// point to Site:PublicUrl, never to the request's Host header.
builder.Services.AddSingleton(AccountEmails.FromConfig(builder.Configuration["Site:PublicUrl"]));
if (builder.Configuration["Email:ResendApiKey"]?.Trim() is { Length: > 0 } resendKey)
{
    var from = builder.Configuration["Email:From"] is { Length: > 0 } configuredFrom ? configuredFrom : "coh3builds <no-reply@coh3builds.com>";
    builder.Services.AddHttpClient(ResendEmailSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
    builder.Services.AddSingleton<IEmailSender>(sp => new ResendEmailSender(sp.GetRequiredService<IHttpClientFactory>(), resendKey, from,
        sp.GetRequiredService<ILogger<ResendEmailSender>>(), builder.Configuration.GetValue("Email:Templates", true)));
}
else
{
    builder.Services.AddSingleton<IEmailSender>(sp => new LogEmailSender(sp.GetRequiredService<ILogger<LogEmailSender>>(),
        sp.GetRequiredService<IHostEnvironment>(), sp.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>()));
}
// Nothing the site takes is big: the largest build (60 steps, each a choice of 6 options with two texts) is ~150 KB
// of JSON. Kestrel's default of 30 MB would let one request make the server read and parse that much.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 256 * 1024);
// New builds a day, per network and for the whole site, and builds kept in all (CreateGuard); Site:Limits overrides.
builder.Services.AddSingleton(sp => new CreateGuard(sp.GetRequiredService<IBuildStore>(),
    builder.Configuration.GetSection("Site:Limits").Get<CreateLimits>() ?? new CreateLimits()));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Every limit is per network: the address, or a whole IPv6 /64 (one home or phone gets one), so a visitor
    // cannot rotate addresses inside it to get more.
    static string Network(HttpContext context) => Networks.Of(context.Connection.RemoteIpAddress);
    // Writes one network sends at the same moment: a person saves one build at a time.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || !context.Request.Path.StartsWithSegments("/api")
            ? RateLimitPartition.GetNoLimiter("reads")
            : RateLimitPartition.GetConcurrencyLimiter(Network(context),
                _ => new ConcurrencyLimiterOptions { PermitLimit = 2, QueueLimit = 0 }));
    // New builds per network: a few an hour (the daily and site-wide caps are in CreateGuard, kept across restarts).
    options.AddPolicy("creates", context => RateLimitPartition.GetSlidingWindowLimiter(Network(context),
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 6 }));
    // Other writes (edit, delete, report): enough to save while editing, not enough to flood.
    options.AddPolicy("writes", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(10) }));
    // The contact form: a few messages an hour per network is plenty for a person, little for a flood.
    options.AddPolicy("contact", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1) }));
    // "Started this build" counts (once per visitor, build and day in the store): a player starts a few alarms an evening.
    options.AddPolicy("uses", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(10) }));
    // Page views (once per visitor, build and day in the store): someone browsing opens many builds.
    options.AddPolicy("views", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(10) }));
    // Likes and unlikes are lighter, but still capped so a script cannot flip them all day.
    options.AddPolicy("likes", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(10) }));
    // Logins and password changes: enough for typos, too few to guess passwords.
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) }));
    // Replay imports: reading a replay takes a second of CPU and some memory, so a few an hour per network.
    options.AddPolicy("imports", context => RateLimitPartition.GetFixedWindowLimiter(Network(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromHours(1) }));
    // New comments: a person writes a few; a flood gets cut after 10 an hour per network.
    options.AddPolicy("comments", context => RateLimitPartition.GetSlidingWindowLimiter(Network(context),
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromHours(1), SegmentsPerWindow = 6 }));
    // New accounts: a few a day per network (in memory; one person needs one).
    options.AddPolicy("register", context => RateLimitPartition.GetSlidingWindowLimiter(Network(context),
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromDays(1), SegmentsPerWindow = 24 }));
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        return new ValueTask(context.HttpContext.Response.WriteAsync(
            """{"errors":["Too many requests from your network. Wait a little and try again."]}""", context.HttpContext.RequestAborted));
    };
});

var app = builder.Build();

if (app.Configuration.GetValue("Site:BehindProxy", false))
    app.UseForwardedHeaders();
// Requests through the site's domain come from the Cloudflare Worker (EdgeProxy): the visitor is the address it sends.
var edgeZone = app.Configuration["Site:EdgeZone"];
var edgeMisses = 0;
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (EdgeProxy.ClientAddress(edgeZone, context.Connection.RemoteIpAddress, request.Headers["CF-Worker"], request.Headers["X-Client-IP"]) is { } visitor)
        context.Connection.RemoteIpAddress = visitor;
    else if (edgeZone is { Length: > 0 } && request.Headers["CF-Worker"] == edgeZone && Interlocked.Increment(ref edgeMisses) <= 5)
        // A Cloudflare address, never a visitor's: it tells whether the ranges in EdgeProxy need updating.
        app.Logger.LogWarning("Request from the {Zone} Worker came from {Address}, outside Cloudflare's ranges: X-Client-IP ignored.",
            edgeZone, context.Connection.RemoteIpAddress);
    await next();
});
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    // img-src also allows the Ladder Tournament's own site: the Pick and Ban page shows the tournament's logo from there
    // (pedido do usuário, 13/12/2026: "pode redirecionar via url direto").
    headers["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' data: https://laddertournament.com.br; style-src 'self'; script-src 'self'; worker-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    await next();
});
app.UseRateLimiter();
// The page and its scripts ask for each other with the deploy's version (AssetVersions): no old copy in any cache mixes in.
var assets = new AssetVersions(app.Environment.WebRootPath);
foreach (var missing in assets.Missing)
    app.Logger.LogWarning("Asset reference not found, served without a version: {Reference}.", missing);
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) && assets.For(context.Request.Path.Value ?? "") is { } served)
    {
        context.Response.ContentType = served.ContentType;
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.WriteAsync(served.Content);
        return;
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // A prototype changes often: never run yesterday's script. Portraits are named by a hash of the
    // icon and never change under the same name, so the browser keeps them for a week.
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
        c.Context.Request.Path.StartsWithSegments("/portraits") ? "public, max-age=604800" : "no-cache",
});

var store = app.Services.GetRequiredService<IBuildStore>();
var catalog = app.Services.GetRequiredService<SiteCatalog>();

// Load the catalog in the background (first run downloads coh3-data), then the base builds, checked against it.
_ = Task.Run(async () =>
{
    var data = await catalog.GetAsync(app.Lifetime.ApplicationStopping);
    BaseBuilds.Seed(baseBuildsFolder, store, data, app.Logger, DateTimeOffset.UtcNow);
});

app.MapGet("/api/catalog", async (CancellationToken cancellationToken) =>
    await catalog.GetAsync(cancellationToken) is { } data
        ? Results.Ok(data)
        : Results.Problem("The unit catalog is not available right now.", statusCode: StatusCodes.Status503ServiceUnavailable));

// What the page needs once: the current game patch (Site:CurrentPatch, the default for new builds) and the last
// patch that changed balance (Site:BalancePatch): a build made before that one may be outdated; a hotfix
// without balance changes (3.0.4) does not flag the builds of the patch before it.
string? Patch(string key) => BuildValidator.ValidPatch(app.Configuration[key]) ? app.Configuration[key] : null;
var currentPatch = Patch("Site:CurrentPatch");
var balancePatch = Patch("Site:BalancePatch") ?? currentPatch;
app.MapGet("/api/site", () => Results.Ok(new { currentPatch, balancePatch }));

app.MapGet("/icons", (string name) =>
    catalog.Portrait(name) is { } png ? Results.File(png, "image/png") : Results.NotFound());

app.MapGet("/api/builds", (string? faction, string? battlegroup, string? vs, string? sort, string? mode) =>
    store.List(Optional(faction), Optional(battlegroup), Optional(vs), sort switch { "new" => BuildSort.New, "used" => BuildSort.Used, _ => BuildSort.Top },
        BuildValidator.Modes.Contains(Optional(mode)) ? Optional(mode) : null));

app.MapGet("/api/builds/{id}", (string id) => store.Get(id) is { } build ? Results.Ok(build) : Results.NotFound());

var createGuard = app.Services.GetRequiredService<CreateGuard>();
// Only a logged-in player publishes; the build shows their CoH3 nickname and links to their profile.
app.MapPost("/api/builds", async (BuildInput input, HttpContext context, CancellationToken cancellationToken) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    var (errors, clean) = BuildValidator.Validate(input with { Author = me.Nickname }, await catalog.GetAsync(cancellationToken));
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    var (verdict, build, _) = await createGuard.TryCreateAsync(clean, Networks.Of(context.Connection.RemoteIpAddress),
        DateTimeOffset.UtcNow, cancellationToken, new BuildOwner(me.Id, me.Username));
    if (verdict is CreateVerdict.SiteDailyLimit or CreateVerdict.SiteFull)
        app.Logger.LogWarning("New build refused: {Verdict}.", verdict); // never who sent it
    return verdict switch
    {
        CreateVerdict.Allowed => Results.Ok(new { build }),
        CreateVerdict.NetworkDailyLimit => Results.Json(new { errors = new[] {
            "Your network published a lot of builds today. Try again tomorrow, or edit one you already published." } },
            statusCode: StatusCodes.Status429TooManyRequests),
        _ => Results.Json(new { errors = new[] { "The site is not taking new builds right now. Try again tomorrow." } },
            statusCode: StatusCodes.Status503ServiceUnavailable),
    };
}).RequireRateLimiting("creates");

// The owner's account changes an owned build; a build from before accounts still changes with its edit token.
app.MapPut("/api/builds/{id}", async (string id, BuildInput input, HttpContext context, CancellationToken cancellationToken) =>
{
    var me = Me(context);
    if (store.Get(id) is not { } existing)
        return Results.NotFound();
    var author = existing.OwnerId is not null && existing.OwnerId == me?.Id ? me.Nickname : input.Author;
    var (errors, clean) = BuildValidator.Validate(input with { Author = author }, await catalog.GetAsync(cancellationToken));
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    return Changed(store.Update(id, EditToken(context.Request), clean, DateTimeOffset.UtcNow, me?.Id), () => Results.Ok(store.Get(id)));
}).RequireRateLimiting("writes");

app.MapDelete("/api/builds/{id}", (string id, HttpContext context) =>
    Changed(store.Delete(id, EditToken(context.Request), Me(context)?.Id), Results.NoContent)).RequireRateLimiting("writes");

// ---------- tournament draft (only the accounts in Site:TournamentUsers) ----------
// The script is outside wwwroot: anyone else gets a 404, as if it did not exist. Not a .js address and never cached (private,
// no-store), so no edge cache can hand one account's answer to another visitor.
var tournamentAccess = TournamentAccess.FromConfig(app.Configuration, app.Environment.ContentRootPath);
// Who may remove any comment and restore hidden ones (and nothing else): Site:CommentModerators, else Site:TournamentUsers.
var commentModerators = CommentModerators.FromConfig(app.Configuration);
app.MapGet("/api/private/tournament", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "private, no-store";
    return tournamentAccess.Script(Me(context)) is { } script
        ? Results.Text(script, "text/javascript; charset=utf-8")
        : Results.NotFound();
});

// ---------- usage statistics (only the admins: Site:TournamentUsers) ----------
// Starts and page views per UTC day, for the last ?days= (30 by default, up to 365). A 404 for anyone else, never cached.
app.MapGet("/api/private/stats", (int? days, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "private, no-store";
    return tournamentAccess.IsListed(Me(context))
        ? Results.Ok(SiteStats.Report(store, days ?? SiteStats.DefaultDays, DateTimeOffset.UtcNow))
        : Results.NotFound();
});

// ---------- accounts ----------

app.MapGet("/api/account/me", (HttpContext context) => Results.Ok(new { account = Me(context) is { } me ? AccountView(me) : null }));

var emailSender = app.Services.GetRequiredService<IEmailSender>();
var accountEmails = app.Services.GetRequiredService<AccountEmails>();
// Confirmation emails (a change of email and "Resend"): 3 an hour per network and per account.
var verifyMail = new MailLimiter();

// A confirmation link for the account's (new) email, tied to that email: it works for 48 hours, once.
async Task<bool> SendVerification(string accountId, string email, CancellationToken cancellationToken)
{
    var token = AccountTokens.Issue(store, accountId, AccountTokens.Verify, AccountTokens.EmailSubject(email), DateTimeOffset.UtcNow);
    return await emailSender.SendAsync(accountEmails.Verify(email, token), cancellationToken);
}

IResult? MailLimited(MailLimiter limiter, HttpContext context, string accountId) =>
    limiter.TryNetwork(Networks.Of(context.Connection.RemoteIpAddress)) && limiter.TryAccount(accountId)
        ? null
        : Results.Json(new { errors = new[] { "A few emails were sent already. Wait an hour and try again." } }, statusCode: StatusCodes.Status429TooManyRequests);

// The email is required for new accounts (it confirms the account and recovers the password); a confirmation link goes to it.
app.MapPost("/api/account/register", async (RegisterInput input, HttpContext context, CancellationToken cancellationToken) =>
{
    var errors = AccountValidator.CheckRegistration(input, out var nickname, out var email);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    var now = DateTimeOffset.UtcNow;
    if (store.CreateAccount(input.Username!, Passwords.Hash(input.Password!), nickname, input.ProfileId, now, email) is not { } account)
        return Results.Json(new { errors = new[] { store.FindAccount(input.Username!) is not null
            ? "This username is taken. Pick another."
            : "This email is already used by another account. Log in, or reset the password from the login page." } },
            statusCode: StatusCodes.Status409Conflict);
    Sessions.Start(context, store, account.Id, now);
    app.Logger.LogInformation("Account created."); // never which
    var emailSent = await SendVerification(account.Id, email!, cancellationToken);
    return Results.Ok(new { account = AccountView(account), emailSent });
}).RequireRateLimiting("register");

// Adds or changes the email (accounts from before emails have none). The current password is asked: the email is how
// the password is recovered, so a borrowed session must not be able to point it elsewhere.
app.MapPut("/api/account/email", async (EmailInput input, HttpContext context, CancellationToken cancellationToken) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (store.FindAccount(me.Username) is not { } found || !Passwords.Verify(found.PasswordHash, input.Password ?? ""))
        return Results.Json(new { errors = new[] { "The current password is wrong." } }, statusCode: StatusCodes.Status403Forbidden);
    var errors = AccountValidator.CheckEmail(input.Email, out var email);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    if (email == me.Email)
        return Results.Ok(new { account = AccountView(me), emailSent = false });
    if (MailLimited(verifyMail, context, me.Id) is { } limited)
        return limited;
    if (store.SetEmail(me.Id, email!) == EmailChange.Taken)
        return Results.Json(new { errors = new[] { "This email is already used by another account." } }, statusCode: StatusCodes.Status409Conflict);
    var emailSent = await SendVerification(me.Id, email!, cancellationToken);
    return Results.Ok(new { account = AccountView(store.GetAccount(me.Id)!), emailSent });
}).RequireRateLimiting("auth");

app.MapPost("/api/account/resend-verification", async (HttpContext context, CancellationToken cancellationToken) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (me.Email is not { } email || me.EmailVerified)
        return Results.BadRequest(new { errors = new[] { "There is no email waiting to be confirmed." } });
    if (MailLimited(verifyMail, context, me.Id) is { } limited)
        return limited;
    return await SendVerification(me.Id, email, cancellationToken)
        ? Results.NoContent()
        : Results.Json(new { errors = new[] { "The email could not be sent right now. Try again later." } }, statusCode: StatusCodes.Status503ServiceUnavailable);
}).RequireRateLimiting("writes");

// The link from the confirmation email (it needs no login: it may be opened on another device). It confirms the email
// only if the account still has the email it was sent to.
app.MapPost("/api/account/verify", (TokenInput input) =>
{
    var now = DateTimeOffset.UtcNow;
    if (AccountTokens.HashOf(input.Token) is { } hash && store.ConsumeToken(hash, AccountTokens.Verify, now) is { } token
        && store.GetAccount(token.AccountId) is { Email: { } email } account
        && AccountTokens.EmailSubject(email) == token.Subject && store.MarkEmailVerified(account.Id, email))
        return Results.NoContent();
    return Results.BadRequest(new { errors = new[] { "This link does not work: it was already used, has expired, or is for an email the account no longer has. Send a new one from your profile." } });
}).RequireRateLimiting("auth");

app.MapPost("/api/account/login", (LoginInput input, HttpContext context) =>
{
    var found = AccountValidator.ValidUsername(input.Username) ? store.FindAccount(input.Username!) : null;
    // A missing account still checks a password, so both answers take as long.
    if (!Passwords.Verify(found?.PasswordHash, input.Password ?? "") || found is not { } ok)
        return Results.Json(new { errors = new[] { "Wrong username or password." } }, statusCode: StatusCodes.Status401Unauthorized);
    Sessions.Start(context, store, ok.Account.Id, DateTimeOffset.UtcNow);
    return Results.Ok(new { account = AccountView(ok.Account) });
}).RequireRateLimiting("auth");

app.MapPost("/api/account/logout", (HttpContext context) =>
{
    Sessions.End(context, store);
    return Results.NoContent();
});

app.MapPut("/api/account/me", (ProfileInput input, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    var errors = AccountValidator.CheckProfile(input.Nickname, input.ProfileId, out var nickname);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    store.UpdateProfile(me.Id, nickname, input.ProfileId);
    return Results.Ok(new { account = AccountView(store.GetAccount(me.Id)!) });
}).RequireRateLimiting("writes");

app.MapPut("/api/account/password", async (PasswordInput input, HttpContext context, CancellationToken cancellationToken) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (store.FindAccount(me.Username) is not { } found || !Passwords.Verify(found.PasswordHash, input.Current ?? ""))
        return Results.Json(new { errors = new[] { "The current password is wrong." } }, statusCode: StatusCodes.Status403Forbidden);
    var errors = AccountValidator.CheckPassword(input.New, me.Username);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    store.SetPassword(me.Id, Passwords.Hash(input.New!));
    await NotifyPasswordChanged(me, cancellationToken);
    return Results.NoContent();
}).RequireRateLimiting("auth");

// "Your password was changed", to a confirmed email only (an unconfirmed one may be a typo: someone else's address).
async Task NotifyPasswordChanged(Account account, CancellationToken cancellationToken)
{
    if (account is { Email: { } email, EmailVerified: true })
        await emailSender.SendAsync(accountEmails.PasswordChanged(email), cancellationToken);
}

// Forgot password: always the same answer, after the same time, whether or not the email has an account, so the form
// tells nobody which emails are here. A link goes only to a confirmed email, at most 3 an hour per account (and the
// endpoint takes 3 an hour per network). The work runs beside a fixed delay: the answer never waits for the email
// provider (so its speed tells nothing), and the CPU work still happens inside the request (where it is billed and
// not throttled).
var resetMail = new MailLimiter();
var forgotAnswer = TimeSpan.FromSeconds(1.5);
app.MapPost("/api/account/forgot", async (EmailInput input, HttpContext context) =>
{
    var errors = AccountValidator.CheckEmail(input.Email, out var email);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    if (!resetMail.TryNetwork(Networks.Of(context.Connection.RemoteIpAddress)))
        return Results.Json(new { errors = new[] { "Too many requests from your network. Wait an hour and try again." } }, statusCode: StatusCodes.Status429TooManyRequests);
    var answer = Task.Delay(forgotAnswer);
    var work = Task.Run(async () =>
    {
        try
        {
            if (store.FindAccountByEmail(email!) is { Email: { } confirmed, EmailVerified: true } account && resetMail.TryAccount(account.Id))
            {
                var token = AccountTokens.Issue(store, account.Id, AccountTokens.Reset, AccountTokens.EmailSubject(confirmed), DateTimeOffset.UtcNow);
                await emailSender.SendAsync(accountEmails.Reset(confirmed, token), CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning("Password reset email failed: {Error}.", ex.GetType().Name);
        }
    });
    await Task.WhenAny(work, answer);
    await answer;
    return Results.Ok(new { message = "If that email belongs to an account with a confirmed email, we sent a link." });
});

// The link from the reset email sets a new password (same rules as always), then ends every session of the account.
// The form is checked before the link is spent; the link works only while the account still has the confirmed email it
// was sent to.
app.MapPost("/api/account/reset", async (ResetInput input, CancellationToken cancellationToken) =>
{
    var invalid = Results.BadRequest(new { errors = new[] { "This link does not work: it was already used or has expired. Ask for a new one." } });
    var now = DateTimeOffset.UtcNow;
    if (AccountTokens.HashOf(input.Token) is not { } hash || store.FindToken(hash, AccountTokens.Reset, now) is not { } found
        || store.GetAccount(found.AccountId) is not { Email: { } email, EmailVerified: true } account || AccountTokens.EmailSubject(email) != found.Subject)
        return invalid;
    var errors = AccountValidator.CheckPassword(input.Password, account.Username);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    if (store.ConsumeToken(hash, AccountTokens.Reset, now) is null)
        return invalid; // used by another request meanwhile
    store.SetPassword(account.Id, Passwords.Hash(input.Password!));
    store.DeleteSessions(account.Id);
    app.Logger.LogInformation("Password reset."); // never whose
    await NotifyPasswordChanged(account, cancellationToken);
    return Results.NoContent();
}).RequireRateLimiting("auth");

// The builds this browser published before accounts (it holds their edit tokens) move to the account.
app.MapPost("/api/account/claim", (ClaimInput input, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    var claimed = (input.Builds ?? []).Take(100)
        .Count(b => b.Id is { Length: <= 32 } && b.Token is { Length: <= 100 } && store.Claim(b.Id, b.Token, new BuildOwner(me.Id, me.Username), me.Nickname));
    return Results.Ok(new { claimed });
}).RequireRateLimiting("writes");

app.MapGet("/api/account/builds", (HttpContext context) =>
    Me(context) is { } me ? Results.Ok(new { builds = store.BuildsBy(me.Id), saved = store.SavedBuilds(me.Id) }) : NeedLogin());

app.MapGet("/api/builds/{id}/save", (string id, HttpContext context) =>
    Me(context) is { } me ? Results.Ok(new { saved = store.IsSaved(me.Id, id) }) : Results.Ok(new { saved = false }));

app.MapPut("/api/builds/{id}/save", (string id, HttpContext context) => SetSaved(id, context, true)).RequireRateLimiting("likes");
app.MapDelete("/api/builds/{id}/save", (string id, HttpContext context) => SetSaved(id, context, false)).RequireRateLimiting("likes");

IResult SetSaved(string id, HttpContext context, bool saved)
{
    if (Me(context) is not { } me)
        return NeedLogin();
    return store.SetSaved(me.Id, id, saved, DateTimeOffset.UtcNow) ? Results.Ok(new { saved }) : Results.NotFound();
}

// A player's public profile: CoH3 nickname, coh3stats link and the builds they published.
app.MapGet("/api/users/{username}", (string username) =>
    AccountValidator.ValidUsername(username) && store.FindAccount(username) is { } found
        ? Results.Ok(new { account = PublicView(found.Account), builds = store.BuildsBy(found.Account.Id) })
        : Results.NotFound());

Account? Me(HttpContext context) => Sessions.Current(context, store, DateTimeOffset.UtcNow);

// ---------- import a build from a replay ----------
// A logged-in player uploads a .rec (the raw file as the body); tools/replay-cli (the vault crate) reads it. One at a time,
// with a time limit, and the file is deleted right after: nothing from it is kept.
var replayCli = app.Configuration["Site:ReplayCli"] is { Length: > 0 } configuredCli ? configuredCli : DefaultReplayCli(app.Environment.ContentRootPath);
var importGate = new SemaphoreSlim(1, 1);
app.MapPost("/api/import/replay", async (HttpContext context, CancellationToken cancellationToken) =>
{
    if (Me(context) is null)
        return NeedLogin();
    var resolver = await catalog.GetResolverAsync(cancellationToken);
    var data = await catalog.GetAsync(cancellationToken);
    if (resolver is null || data is null || !File.Exists(replayCli))
        return ImportError("Importing replays is not available right now.", StatusCodes.Status503ServiceUnavailable);
    // Replays are bigger than the 256 KB every other request may send.
    if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        size.MaxRequestBodySize = ReplayImport.MaxBytes;
    if (context.Request.ContentLength is > ReplayImport.MaxBytes)
        return ImportError("This file is too big for a replay (20 MB at most).", StatusCodes.Status413PayloadTooLarge);
    if (!await importGate.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken))
        return ImportError("Another replay is being read. Try again in a moment.", StatusCodes.Status503ServiceUnavailable);
    var temp = Path.Combine(Path.GetTempPath(), $"coh3-import-{Guid.NewGuid():N}.rec");
    try
    {
        await using (var file = File.Create(temp))
            await context.Request.Body.CopyToAsync(file, cancellationToken);
        if (new FileInfo(temp).Length < 1024)
            return ImportError("This is not a CoH3 replay (.rec).", StatusCodes.Status400BadRequest);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return Results.Ok(await ReplayImport.ReadAsync(temp, replayCli, resolver, data, timeout.Token));
    }
    catch (Coh3Builds.GameData.Parsing.ReplayParseException)
    {
        return ImportError("Could not read this replay. Is it a Company of Heroes 3 .rec file from a recent patch?", StatusCodes.Status400BadRequest);
    }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return ImportError("This file is too big for a replay (20 MB at most).", StatusCodes.Status413PayloadTooLarge);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        return ImportError("Reading this replay took too long.", StatusCodes.Status400BadRequest);
    }
    finally
    {
        importGate.Release();
        try { File.Delete(temp); } catch (IOException) { }
    }
}).RequireRateLimiting("imports");

app.MapPost("/api/builds/{id}/report", (string id) =>
    store.Report(id) ? Results.NoContent() : Results.NotFound()).RequireRateLimiting("writes");

// Contact form: kept in the build store for the owner (no email is sent). A filled hidden field (a bot) gets
// the same answer and nothing is kept. Only the kind is logged, never what the visitor wrote.
app.MapPost("/api/contact", (ContactInput input) =>
{
    if (ContactValidator.IsBot(input))
        return Results.NoContent();
    var (errors, message) = ContactValidator.Validate(input, DateTimeOffset.UtcNow);
    if (errors.Count > 0)
        return Results.BadRequest(new { errors });
    store.SaveContact(message!);
    app.Logger.LogInformation("Contact message received ({Kind}).", message!.Kind);
    return Results.NoContent();
}).RequireRateLimiting("contact");

// Likes: the browser sends its random visitor id in X-Visitor (no account).
app.MapGet("/api/builds/{id}/like", (string id, HttpRequest request) =>
{
    if (Visitor(request) is not { } visitor)
        return BadVisitor();
    if (store.Get(id) is null)
        return Results.NotFound();
    var (liked, likes) = store.LikeState(id, visitor);
    return Results.Ok(new { liked, likes });
});

app.MapPut("/api/builds/{id}/like", (string id, HttpContext context) =>
{
    if (Visitor(context.Request) is not { } visitor)
        return BadVisitor();
    var result = store.Like(id, visitor, Networks.Of(context.Connection.RemoteIpAddress), DateTimeOffset.UtcNow);
    if (result == LikeResult.NotFound)
        return Results.NotFound();
    if (result == LikeResult.TooManyFromNetwork)
        return Results.Json(new { errors = new[] { "This network already liked this build a few times." } }, statusCode: StatusCodes.Status429TooManyRequests);
    var (liked, likes) = store.LikeState(id, visitor);
    return Results.Ok(new { liked, likes });
}).RequireRateLimiting("likes");

app.MapDelete("/api/builds/{id}/like", (string id, HttpRequest request) =>
{
    if (Visitor(request) is not { } visitor)
        return BadVisitor();
    if (!store.Unlike(id, visitor))
        return Results.NotFound();
    var (liked, likes) = store.LikeState(id, visitor);
    return Results.Ok(new { liked, likes });
}).RequireRateLimiting("likes");

// The page says once per load that the visitor pressed Start on a build; counted once per visitor, build and UTC day.
app.MapPost("/api/builds/{id}/use", (string id, HttpRequest request) =>
{
    if (Visitor(request) is not { } visitor)
        return BadVisitor();
    var (result, uses) = store.Use(id, visitor, DateTimeOffset.UtcNow);
    return result == UseResult.NotFound ? Results.NotFound() : Results.Ok(new { uses, counted = result == UseResult.Counted });
}).RequireRateLimiting("uses");

// The build page says once per load that it was opened; counted once per visitor, build and UTC day.
app.MapPost("/api/builds/{id}/view", (string id, HttpRequest request) =>
{
    if (Visitor(request) is not { } visitor)
        return BadVisitor();
    var (result, views) = store.View(id, visitor, DateTimeOffset.UtcNow);
    return result == UseResult.NotFound ? Results.NotFound() : Results.Ok(new { views, counted = result == UseResult.Counted });
}).RequireRateLimiting("views");

// ---------- comments under a build (Comments.cs) ----------
// Anyone reads them; an account writes, edits its own and reports others' (once each). The comment's author, the build's
// owner and a moderator delete one; a moderator also sees the ones hidden by reports and can restore them. The text never
// goes to the log.
const int commentsPage = 50;
app.MapGet("/api/builds/{id}/comments", (string id, string? before, HttpContext context) =>
{
    if (store.Get(id) is not { } build)
        return Results.NotFound();
    var me = Me(context);
    var moderator = commentModerators.Allows(me);
    var all = store.Comments(id, includeHidden: moderator);
    // "Load more": the ones after the last comment the page already has.
    var start = before is null ? 0 : all.ToList().FindIndex(c => c.Id == before) + 1;
    var page = all.Skip(start).Take(commentsPage).ToList();
    return Results.Ok(new
    {
        comments = page.Select(c => CommentView(c, build, me, moderator)),
        more = start + page.Count < all.Count,
        total = all.Count(c => !c.Hidden),
        moderator,
    });
});

app.MapPost("/api/builds/{id}/comments", (string id, CommentInput input, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (CommentRules.Check(input.Text, out var text) is { } error)
        return Results.BadRequest(new { errors = new[] { error } });
    if (store.Get(id) is not { } build)
        return Results.NotFound();
    // A ceiling per build (hidden ones count): the public list reads all of a build's comments, so it must stay bounded.
    if (store.Comments(id, includeHidden: true).Count >= CommentRules.MaxPerBuild)
        return Results.Json(new { errors = new[] { "This build has too many comments already." } }, statusCode: StatusCodes.Status409Conflict);
    if (store.AddComment(id, me, text, DateTimeOffset.UtcNow) is not { } comment)
        return Results.NotFound();
    return Results.Ok(new { comment = CommentView(comment, build, me, commentModerators.Allows(me)) });
}).RequireRateLimiting("comments");

app.MapPut("/api/comments/{id}", (string id, CommentInput input, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (store.GetComment(id) is not { } comment)
        return Results.NotFound();
    if (comment.AccountId != me.Id)
        return Results.Json(new { errors = new[] { "Only its author can change this comment." } }, statusCode: StatusCodes.Status403Forbidden);
    if (CommentRules.Check(input.Text, out var text) is { } error)
        return Results.BadRequest(new { errors = new[] { error } });
    if (!store.EditComment(id, me.Id, text, DateTimeOffset.UtcNow) || store.GetComment(id) is not { } edited)
        return Results.NotFound();
    return Results.Ok(new { comment = CommentView(edited, store.Get(edited.BuildId), me, commentModerators.Allows(me)) });
}).RequireRateLimiting("writes");

app.MapDelete("/api/comments/{id}", (string id, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (store.GetComment(id) is not { } comment)
        return Results.NotFound();
    var build = store.Get(comment.BuildId);
    var moderator = commentModerators.Allows(me);
    if (!MayDeleteComment(comment, build, me, moderator))
        return Results.Json(new { errors = new[] { "Only its author, the build's author or a moderator can delete this comment." } },
            statusCode: StatusCodes.Status403Forbidden);
    if (!store.DeleteComment(id))
        return Results.NotFound();
    if (comment.AccountId != me.Id && build?.OwnerId != me.Id)
        app.Logger.LogInformation("Comment removed by a moderator."); // never which, whose or what it said
    return Results.NoContent();
}).RequireRateLimiting("writes");

app.MapPost("/api/comments/{id}/report", (string id, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    return store.ReportComment(id, me.Id) switch
    {
        CommentReport.NotFound => Results.NotFound(),
        CommentReport.Own => Results.BadRequest(new { errors = new[] { "You cannot report your own comment." } }),
        _ => Results.NoContent(),
    };
}).RequireRateLimiting("writes");

app.MapPost("/api/comments/{id}/restore", (string id, HttpContext context) =>
{
    if (Me(context) is not { } me)
        return NeedLogin();
    if (!commentModerators.Allows(me))
        return Results.Json(new { errors = new[] { "Only a moderator can do this." } }, statusCode: StatusCodes.Status403Forbidden);
    return store.RestoreComment(id) ? Results.NoContent() : Results.NotFound();
}).RequireRateLimiting("writes");

// Optional server modules built outside this repository (Private/extensions, copied in at deploy); none here by default.
SiteExtensions.Load(Path.Combine(app.Environment.ContentRootPath, "Private", "extensions"),
    new SiteExtensionHost(app, app.Services.GetRequiredService<IDocumentStore>(), store, Me, tournamentAccess));

app.Run();

// 16–64 URL-safe characters: what the page makes (a UUID), and nothing that could be a lot of data.
static string? Visitor(HttpRequest request) =>
    request.Headers.TryGetValue("X-Visitor", out var value) &&
    System.Text.RegularExpressions.Regex.IsMatch(value.ToString(), "^[A-Za-z0-9_-]{16,64}$")
        ? value.ToString()
        : null;

static IResult BadVisitor() =>
    Results.Json(new { errors = new[] { "Missing or invalid visitor id." } }, statusCode: StatusCodes.Status400BadRequest);

static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

static IResult ImportError(string message, int status) => Results.Json(new { errors = new[] { message } }, statusCode: status);

// The replay reader: next to the app (the hosted image puts it there), else the one built in the repo (tools/replay-cli).
static string DefaultReplayCli(string contentRoot)
{
    var exe = OperatingSystem.IsWindows() ? "replay-cli.exe" : "replay-cli";
    var beside = Path.Combine(AppContext.BaseDirectory, exe);
    if (File.Exists(beside))
        return beside;
    for (var dir = new DirectoryInfo(contentRoot); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "Coh3Builds.sln")))
            return Path.Combine(dir.FullName, "tools", "replay-cli", "target", "release", exe);
    return beside;
}

static bool MayDeleteComment(BuildComment comment, Build? build, Account me, bool moderator) =>
    moderator || comment.AccountId == me.Id || (build?.OwnerId is { } owner && owner == me.Id);

// What the page sees of a comment: never the account id. `hidden` and `reports` only for a moderator.
static object CommentView(BuildComment c, Build? build, Account? me, bool moderator) => new
{
    c.Id, c.Author, c.Username, c.Text, c.CreatedAt, c.EditedAt,
    Mine = me is not null && c.AccountId == me.Id,
    CanDelete = me is not null && MayDeleteComment(c, build, me, moderator),
    Hidden = moderator && c.Hidden ? true : (bool?)null,
    Reports = moderator && c.Reports > c.Cleared ? c.Reports - c.Cleared : (int?)null,
};

static IResult NeedLogin() =>
    Results.Json(new { errors = new[] { "Log in to do this." } }, statusCode: StatusCodes.Status401Unauthorized);

// What the page sees of the logged-in account (never the password hash or the session). Only here is the email shown.
// `tournament`: whether this account sees the tournament draft (Site:TournamentUsers). `commentModerator`: whether it
// may remove any comment (CommentModerators). `stats`: whether it sees the usage statistics (an admin: Site:TournamentUsers).
object AccountView(Account a) => new { a.Username, a.Nickname, a.ProfileId, a.Coh3StatsUrl, a.CreatedAt, a.Email, a.EmailVerified,
    Tournament = tournamentAccess.Allows(a), CommentModerator = commentModerators.Allows(a),
    Stats = tournamentAccess.IsListed(a) };

// What anyone sees on a profile (never the email).
static object PublicView(Account a) => new { a.Username, a.Nickname, a.ProfileId, a.Coh3StatsUrl };

static string? EditToken(HttpRequest request) =>
    request.Headers.TryGetValue("X-Edit-Token", out var token) ? token.ToString() : null;

static IResult Changed(ChangeResult result, Func<IResult> done) => result switch
{
    ChangeResult.Done => done(),
    ChangeResult.NotFound => Results.NotFound(),
    _ => Results.Json(new { errors = new[] { "Only the browser that published this build can change it." } }, statusCode: StatusCodes.Status403Forbidden),
};
