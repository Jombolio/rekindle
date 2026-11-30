using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Rekindle.Server;
using Rekindle.Server.Authorization;
using Rekindle.Core.Database;
using Rekindle.Core.Repositories;
using Rekindle.Core.Services;
using Rekindle.Core.Update;
using Rekindle.Server.Controllers;
using Rekindle.Server.Landing;

// Self-update commands (--update, --dev-update, --check-update) run instead of
// the server and exit; see UpdateCommand.
string? updateCommand;
string[] hostArgs;
try
{
    updateCommand = UpdateCommand.Extract(args, out hostArgs);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Environment.ExitCode = 2;
    return;
}
if (updateCommand is not null)
{
    Environment.ExitCode = await UpdateCommand.RunAsync(updateCommand, hostArgs);
    return;
}

// Remove backups a previous update couldn't delete while they were in use.
try { Rekindle.Core.Update.UpdateInstaller.CleanupLeftovers(AppContext.BaseDirectory); }
catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

var builder = WebApplication.CreateBuilder(hostArgs);

// Configure large file uploads globally to prevent Kestrel connection resets
builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
{
    options.Limits.MaxRequestBodySize = 4_294_967_296; // 4 GB
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 4_294_967_296; // 4 GB
});

// ------------------------------------------------------------------
// Options
// ------------------------------------------------------------------
builder.Services.Configure<RekindleOptions>(opts =>
{
    var r = builder.Configuration.GetSection("Rekindle");
    var j = builder.Configuration.GetSection("Jwt");

    opts.DataPath = r["DataPath"] ?? "/config";
    opts.CachePath = r["CachePath"] ?? "/cache";

    if (long.TryParse(r["CacheMaxSizeBytes"], out var cacheSize))
        opts.CacheMaxSizeBytes = cacheSize;

    opts.Jwt.Issuer    = j["Issuer"]   ?? "Rekindle";
    opts.Jwt.Audience  = j["Audience"] ?? "Rekindle";
    opts.Jwt.Secret    = j["Secret"]   ?? string.Empty;

    if (int.TryParse(j["ExpiryDays"], out var expiry))
        opts.Jwt.ExpiryDays = expiry;
});

// Normalize DataPath and CachePath to absolute so PhysicalFile never gets a relative path.
builder.Services.PostConfigure<RekindleOptions>(opts =>
{
    opts.DataPath  = Path.GetFullPath(opts.DataPath);
    opts.CachePath = Path.GetFullPath(opts.CachePath);
});

// The administrator's contact links for the landing page. Bound with change
// tracking, so editing appsettings.json updates the page without a restart.
builder.Services.Configure<LandingOptions>(builder.Configuration.GetSection("Rekindle"));
builder.Services.AddSingleton<LandingPage>();

// ------------------------------------------------------------------
// Database — factory resolved lazily so config overrides are in effect
// ------------------------------------------------------------------
builder.Services.AddSingleton<DbConnectionFactory>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<RekindleOptions>>().Value;
    Directory.CreateDirectory(opts.DataPath);

    // Persist JWT secret to disk if not explicitly configured
    opts.Jwt.Secret = ResolveJwtSecret(opts.DataPath, opts.Jwt.Secret);

    var dbPath = Path.Combine(opts.DataPath, "rekindle.db");
    return new DbConnectionFactory($"Data Source={dbPath};");
});

builder.Services.AddScoped<DbInitializer>();

// ------------------------------------------------------------------
// Repositories & Services
// ------------------------------------------------------------------
builder.Services.AddScoped<UserRepository>();
builder.Services.AddScoped<LibraryRepository>();
builder.Services.AddScoped<ScanScheduleRepository>();
builder.Services.AddScoped<MediaRepository>();
builder.Services.AddScoped<ProgressRepository>();
builder.Services.AddScoped<ReadMarkRepository>();
builder.Services.AddScoped<TrackingIgnoreRepository>();
builder.Services.AddScoped<ProgressSummaryService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddSingleton<SetupTokenService>();
builder.Services.AddSingleton<ScanProgressTracker>();
builder.Services.AddScoped<LibraryScannerService>();
builder.Services.AddSingleton<ArchiveService>();
builder.Services.AddSingleton<BookService>();
builder.Services.AddScoped<MetadataRepository>();
builder.Services.AddSingleton(sp => new AniListRateLimiter(time: sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<AniListService>();
builder.Services.AddSingleton<MalService>();
builder.Services.AddSingleton<ComicVineService>();
builder.Services.AddScoped<MetadataScraperService>();

var coverChannel = Channel.CreateUnbounded<CoverJob>(new UnboundedChannelOptions { SingleReader = true });
builder.Services.AddSingleton(coverChannel);
builder.Services.AddHostedService<CoverGenerationService>();

// Scheduled library scans. Registered as itself too, so tests can run a check.
builder.Services.AddSingleton(TimeProvider.System);

// Linked AniList accounts. Tokens are encrypted with Data Protection keys kept
// in the data folder, so they survive restarts and updates (the default key
// folder is per OS user, and would be lost if the service account changed).
// The folder is set from the resolved options, not read from configuration
// here, so it follows DataPath however that is set.
builder.Services.AddDataProtection().SetApplicationName("Rekindle");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IOptions<RekindleOptions>, ILoggerFactory>((keys, rekindle, loggers) =>
        keys.XmlRepository = new FileSystemXmlRepository(
            new DirectoryInfo(Path.Combine(rekindle.Value.DataPath, "keys")), loggers));
builder.Services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
builder.Services.AddScoped<LinkedAccountRepository>();
builder.Services.AddSingleton(sp => new AniListClient(
    new HttpClient { Timeout = TimeSpan.FromSeconds(15) },
    sp.GetRequiredService<AniListRateLimiter>(),
    sp.GetRequiredService<ILogger<AniListClient>>()));
builder.Services.AddScoped<AniListSyncService>();
builder.Services.AddScoped<AniListImportService>();
builder.Services.AddSingleton<AniListSyncQueue>();
builder.Services.AddHostedService<AniListSyncWorker>();
builder.Services.AddSingleton<ScheduledScanService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ScheduledScanService>());

// ------------------------------------------------------------------
// Authentication
// JWT parameters are configured post-startup via IPostConfigureOptions
// so the resolved secret (from disk if needed) is always used.
// ------------------------------------------------------------------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddSingleton<IPostConfigureOptions<JwtBearerOptions>, JwtBearerPostConfigure>();
builder.Services.AddSingleton<IAuthorizationHandler, MinPermissionLevelHandler>();
builder.Services.AddAuthorization(opts =>
{
    opts.AddPolicy(PermissionPolicies.CanDownload,
        p => p.AddRequirements(new MinPermissionLevelRequirement(2)));
    opts.AddPolicy(PermissionPolicies.CanManageMedia,
        p => p.AddRequirements(new MinPermissionLevelRequirement(3)));
    opts.AddPolicy(PermissionPolicies.IsAdmin,
        p => p.AddRequirements(new MinPermissionLevelRequirement(4)));
});
builder.Services.AddControllers();

// ------------------------------------------------------------------
// Rate limiting — throttle the auth endpoints so an attacker can't brute-force
// credentials or DoS the server by flooding the expensive Argon2 login path.
// Partitioned per client IP; other endpoints are unaffected.
// ------------------------------------------------------------------
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
    {
        var key = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
    });
});

// ------------------------------------------------------------------
// App
// ------------------------------------------------------------------
var app = builder.Build();

// Settings added since the administrator's appsettings.json was written are
// added to it with their defaults, whatever way the server was updated.
UpgradeSettings(app);

// Trigger DB factory creation (resolves secret, creates dirs) then init schema
using (var scope = app.Services.CreateScope())
{
    _ = scope.ServiceProvider.GetRequiredService<DbConnectionFactory>();
    var dbInit = scope.ServiceProvider.GetRequiredService<DbInitializer>();
    await dbInit.InitializeAsync();

    // If no admin exists yet, generate a setup token and print it to the log.
    // The token must be supplied to POST /api/auth/setup — a remote attacker
    // who can reach the port cannot read server stdout and therefore cannot
    // claim the admin account before the legitimate owner.
    var userRepo = scope.ServiceProvider.GetRequiredService<UserRepository>();
    if (!await userRepo.AdminExistsAsync())
    {
        var setupTokenService = app.Services.GetRequiredService<SetupTokenService>();
        var token = setupTokenService.Generate();
        var logger = app.Services.GetRequiredService<ILogger<Program>>();
        logger.LogWarning("════════════════════════════════════════════════════════");
        logger.LogWarning("  REKINDLE FIRST-TIME SETUP");
        logger.LogWarning("  No admin account exists. Use the token below to");
        logger.LogWarning("  complete setup via POST /api/auth/setup.");
        logger.LogWarning("  Setup token: {Token}", token);
        logger.LogWarning("  This token is one-time and invalidated after use.");
        logger.LogWarning("════════════════════════════════════════════════════════");
    }
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
LandingPage.Map(app);

await app.RunAsync();

// ------------------------------------------------------------------
// Settings upgrade
// ------------------------------------------------------------------
static void UpgradeSettings(WebApplication app)
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    var path = Path.Combine(app.Environment.ContentRootPath, "appsettings.json");
    try
    {
        using var stream = typeof(Program).Assembly
            .GetManifestResourceStream("Rekindle.Server.appsettings.default.json");
        if (stream is null) return;
        using var reader = new StreamReader(stream);

        var result = SettingsMerger.UpgradeFile(path, reader.ReadToEnd());
        if (result is not null)
            logger.LogInformation("Added new settings to {Path}, with their defaults: {Settings}",
                path, string.Join(", ", result.Added));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        // A read-only install folder: the settings still use their defaults.
        logger.LogInformation("Couldn't add new settings to {Path} ({Reason}); they use their defaults",
            path, e.Message);
    }
}

// ------------------------------------------------------------------
// JWT secret resolution
// ------------------------------------------------------------------
static string ResolveJwtSecret(string dataPath, string configured)
{
    if (!string.IsNullOrWhiteSpace(configured))
        return configured;

    var keyFile = Path.Combine(dataPath, "jwt_secret.key");
    if (File.Exists(keyFile))
        return File.ReadAllText(keyFile).Trim();

    var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    File.WriteAllText(keyFile, secret);
    return secret;
}

// ------------------------------------------------------------------
// Post-configure JWT bearer to pick up the resolved secret from options
// ------------------------------------------------------------------
internal sealed class JwtBearerPostConfigure(IOptions<RekindleOptions> rekindleOptions)
    : IPostConfigureOptions<JwtBearerOptions>
{
    public void PostConfigure(string? name, JwtBearerOptions options)
    {
        var jwt = rekindleOptions.Value.Jwt;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret));

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer           = true,
            ValidateAudience         = true,
            ValidateLifetime         = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer              = jwt.Issuer,
            ValidAudience            = jwt.Audience,
            IssuerSigningKey         = key
        };

        // Per-request revocation: re-check the user against the DB on every
        // authenticated request so a deleted account loses access immediately
        // and a permission downgrade takes effect now, rather than lingering
        // until the (up to 30-day) token expires. Costs one indexed PK lookup.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var principal = context.Principal;
                var userId = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                             ?? principal?.FindFirst("sub")?.Value;
                if (userId is null)
                {
                    context.Fail("Token has no subject claim.");
                    return;
                }

                var users = context.HttpContext.RequestServices.GetRequiredService<UserRepository>();
                var user = await users.GetByIdAsync(userId);
                if (user is null)
                {
                    // Account was deleted after the token was issued.
                    context.Fail("User no longer exists.");
                    return;
                }

                // Overwrite the token's permission_level with the current DB value
                // so MinPermissionLevelHandler authorizes against live data. What
                // the token itself asserted is preserved first — after the
                // overwrite the two agree by construction, so nothing downstream
                // could otherwise tell that the level had drifted.
                if (principal!.Identity is ClaimsIdentity identity)
                {
                    var stale = identity.FindFirst("permission_level");
                    if (stale is not null)
                    {
                        identity.AddClaim(new Claim(TokenRenewal.TokenPermissionLevelClaim, stale.Value));
                        identity.RemoveClaim(stale);
                    }
                    identity.AddClaim(new Claim("permission_level", user.PermissionLevel.ToString()));
                }

                // Hand back a replacement before this token lapses. The expiry is
                // absolute and there is no refresh flow, so without this an active
                // session dies mid-use and the only way back in is a manual
                // re-login. Renewing off normal traffic costs nothing extra: once
                // the client persists the new token it is far from expiry again,
                // so the header stops being emitted.
                var jwtOpts = context.HttpContext.RequestServices
                    .GetRequiredService<IOptions<RekindleOptions>>().Value.Jwt;
                if (TokenRenewal.ShouldRenew(principal!, user.PermissionLevel, jwtOpts.ExpiryDays))
                {
                    var auth = context.HttpContext.RequestServices.GetRequiredService<AuthService>();
                    context.Response.Headers[TokenRenewal.HeaderName] = auth.GenerateToken(user);
                }
            }
        };
    }
}

// Required for WebApplicationFactory<Program> in integration tests
public partial class Program { }
