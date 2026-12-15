using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PaymentOrchestrator;
using PaymentOrchestrator.Contracts;
using PaymentOrchestrator.Database;
using PaymentOrchestrator.Services;
using PaymentOrchestrator.Services.AllSecure;
using PaymentOrchestrator.Services.Cybersource;
using Scalar.AspNetCore;
using System.Reflection;
using System.Threading.RateLimiting;

// ==================== Settings ====================

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
bool isDevelopment = builder.Environment.IsDevelopment();
TimeSpan webhookTimeout = TimeSpan.FromSeconds(10);
TimeSpan gatewayDocsTimeout = TimeSpan.FromSeconds(10);
TimeSpan prometheusTimeout = TimeSpan.FromSeconds(5);
const int GatewayCallbacksPerMinute = 600;

// ==================== Services ====================

builder.Services.AddDbContextPool<AppDbContext>(options => options
    .UseNpgsql(builder.Configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is missing."))
    .UseSnakeCaseNamingConvention()
    .EnableDetailedErrors(isDevelopment));

builder.Services.AddDataProtection()
    .SetApplicationName("PaymentOrchestrator")
    .PersistKeysToDbContext<AppDbContext>()
    .ProtectKeysFromConfiguration(builder.Configuration);

builder.Services.AddIdentityApiEndpoints<IdentityUser>(options => options.Password = isDevelopment
        ? new PasswordOptions { RequiredLength = 4, RequireDigit = false, RequireLowercase = false, RequireUppercase = false, RequireNonAlphanumeric = false }
        : new PasswordOptions { RequiredLength = 12 })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>();
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, BackendKeyHandler>(BackendKeyHandler.SchemeName, null);
builder.Services.AddAuthorization();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    if (builder.Configuration["ForwardedHeaders:KnownNetwork"] is { } knownNetwork)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(knownNetwork));
    }
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(ApiEndpoints.CallbackRateLimitPolicy, context => PerClientIp(context, GatewayCallbacksPerMinute));
});

builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>(tags: ["ready"]);
builder.Services.AddScoped<CybersourceGateway>();
builder.Services.AddScoped<AllSecureGateway>();
builder.Services.AddHttpClient(PeriodicJobs.WebhookClient, client => client.Timeout = webhookTimeout);
builder.Services.AddHttpClient(GatewayDocs.Client, client => client.Timeout = gatewayDocsTimeout);
builder.Services.AddHttpClient(Monitoring.Client, client =>
{
    client.Timeout = prometheusTimeout;
    if (builder.Configuration["Prometheus:BaseUrl"] is { Length: > 0 } prometheusUrl)
    {
        client.BaseAddress = new Uri(prometheusUrl);
    }
});
builder.Services.AddHostedService<PeriodicJobs>();

WebApplication app = builder.Build();

// ==================== Startup: migrate the database and seed the users ====================

using (IServiceScope scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    await SeedRolesAndUsersAsync(scope.ServiceProvider, SeedUsers(app.Configuration, isDevelopment));
}

// ==================== Middleware and routes ====================

app.UseForwardedHeaders();
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
        ? badRequest.StatusCode
        : StatusCodes.Status500InternalServerError
});
app.UseStatusCodePages();
app.UseRateLimiter();

app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = registration => registration.Tags.Contains("ready") });
app.MapGet("/version", () => new { version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion })
    .WithSummary("Show the version of the service")
    .WithDescription("Returns the version of the build that runs. It needs no login.");
foreach (string coffeePath in new[] { "/coffee", "/api/coffee" })
{
    app.MapGet(coffeePath, () => Results.Text(
        "I'm a teapot. The server refuses the attempt to brew coffee with a teapot.\nhttps://www.rfc-editor.org/info/rfc2324/#ref-COKE\n",
        statusCode: StatusCodes.Status418ImATeapot))
        .WithSummary("Ask the service to brew coffee")
        .WithDescription("Always returns 418, because the service is a teapot. It needs no login.");
}
app.MapApiEndpoints();

if (isDevelopment)
{
    app.MapOpenApi();
    app.MapScalarApiReference(options => options.DisableAgent().WithOperationTitleSource(OperationTitleSource.Path));
    app.MapGet("/", () => Results.Redirect("/scalar"));
}

await app.RunAsync();

// ==================== Local functions ====================

static RateLimitPartition<string> PerClientIp(HttpContext context, int permitsPerMinute)
{
    return RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitsPerMinute, Window = TimeSpan.FromMinutes(1) });
}

static async Task SeedRolesAndUsersAsync(IServiceProvider services, IEnumerable<(string UserName, string Password, string Role)> seedUsers)
{
    RoleManager<IdentityRole> roles = services.GetRequiredService<RoleManager<IdentityRole>>();
    UserManager<IdentityUser> users = services.GetRequiredService<UserManager<IdentityUser>>();
    foreach (string role in new[] { Roles.User, Roles.Admin })
    {
        if (!await roles.RoleExistsAsync(role))
        {
            await roles.CreateAsync(new IdentityRole(role));
        }
    }

    foreach ((string userName, string password, string role) in seedUsers)
    {
        if (await users.FindByNameAsync(userName) is not null)
        {
            continue;
        }

        IdentityUser user = new(userName);
        IdentityResult result = await users.CreateAsync(user, password);
        if (result.Succeeded)
        {
            result = await users.AddToRoleAsync(user, role);
        }

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }
}

static IEnumerable<(string UserName, string Password, string Role)> SeedUsers(IConfiguration configuration, bool isDevelopment)
{
    if (configuration["BootstrapAdmin:UserName"] is { Length: > 0 } adminUserName
        && configuration["BootstrapAdmin:Password"] is { Length: > 0 } adminPassword)
    {
        yield return (adminUserName, adminPassword, Roles.Admin);
    }

    if (isDevelopment)
    {
        yield return ("user", "user", Roles.User);
        yield return ("admin", "admin", Roles.Admin);
    }
}
