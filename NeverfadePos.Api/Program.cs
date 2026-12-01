using Scalar.AspNetCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Middleware;
using NeverfadePos.Api.Services.Absensi;
using NeverfadePos.Api.Services.Attendance;
using NeverfadePos.Api.Services.Auth;
using NeverfadePos.Api.Services.Mfa;
using NeverfadePos.Api.Services.Customer;
using NeverfadePos.Api.Services.Karyawan;
using NeverfadePos.Api.Services.Job;
using NeverfadePos.Api.Services.Observability;
using NeverfadePos.Api.Services.Laporan;
using NeverfadePos.Api.Services.Product;
using NeverfadePos.Api.Services.PlatformAuth;
using NeverfadePos.Api.Services.PlatformBootstrap;
using NeverfadePos.Api.Services.PlatformTenant;
using NeverfadePos.Api.Services.Payment;
using NeverfadePos.Api.Services.Finance;
using NeverfadePos.Api.Services.Restaurant;
using NeverfadePos.Api.Services.Laundry;
using NeverfadePos.Api.Services.Retail;
using NeverfadePos.Api.Payments.Xendit;
using NeverfadePos.Api.Payments.Midtrans;
using NeverfadePos.Api.Payments;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Settings;
using NeverfadePos.Api.Services.SharedPos;
using NeverfadePos.Api.Services.StockHistory;
using NeverfadePos.Api.Services.Tenant;
using NeverfadePos.Api.Services.Transaction;
using NeverfadePos.Api.Services.WhatsApp;

var builder = WebApplication.CreateBuilder(args);

// Credentials are mounted read-only by the VPS deployment from a root-only host file.
// Keep Midtrans secrets out of source control, image layers, and container environment metadata.
builder.Configuration.AddJsonFile(
    "/run/secrets/neverfade-midtrans-sandbox.json",
    optional: true,
    reloadOnChange: false);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings:DefaultConnection missing.");

var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32)
    throw new InvalidOperationException("Jwt:Key missing or shorter than 32 characters.");

var jwtIssuer = builder.Configuration["Jwt:Issuer"];
if (string.IsNullOrWhiteSpace(jwtIssuer))
    throw new InvalidOperationException("Jwt:Issuer missing.");

var jwtAudience = builder.Configuration["Jwt:Audience"];
if (string.IsNullOrWhiteSpace(jwtAudience))
    throw new InvalidOperationException("Jwt:Audience missing.");

var platformJwtKey = builder.Configuration["PlatformJwt:Key"];
if (string.IsNullOrWhiteSpace(platformJwtKey) || platformJwtKey.Length < 32)
    throw new InvalidOperationException("PlatformJwt:Key missing or shorter than 32 characters.");

var platformJwtIssuer = builder.Configuration["PlatformJwt:Issuer"];
if (string.IsNullOrWhiteSpace(platformJwtIssuer))
    throw new InvalidOperationException("PlatformJwt:Issuer missing.");

var platformJwtAudience = builder.Configuration["PlatformJwt:Audience"];
if (string.IsNullOrWhiteSpace(platformJwtAudience))
    throw new InvalidOperationException("PlatformJwt:Audience missing.");

if (platformJwtKey == jwtKey || platformJwtIssuer == jwtIssuer || platformJwtAudience == jwtAudience)
    throw new InvalidOperationException("Platform JWT key, issuer, and audience must be separate from tenant JWT configuration.");

var allowedOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

if (!builder.Environment.IsDevelopment() && allowedOrigins.Length == 0)
    throw new InvalidOperationException("Cors:AllowedOrigins missing in production.");

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var details = context.ModelState
                .Where(entry => entry.Value?.Errors.Count > 0)
                .SelectMany(entry => entry.Value!.Errors.Select(error => new NeverfadePos.Api.Common.ApiErrorDetail
                {
                    Field = entry.Key,
                    Code = "FIELD_INVALID",
                    Message = string.IsNullOrWhiteSpace(error.ErrorMessage) ? "Nilai field tidak valid." : error.ErrorMessage
                }))
                .ToArray();
            var correlationId = context.HttpContext.TraceIdentifier;
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["X-Correlation-Id"] = correlationId;
            return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(new NeverfadePos.Api.Common.ApiErrorResponse
            {
                Code = "VALIDATION_FAILED",
                Message = "Periksa kembali data yang dikirim.",
                CorrelationId = correlationId,
                Details = details
            });
        };
    });

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<NeverfadePos.Api.Common.BearerSecuritySchemeTransformer>();
});

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddCors(options =>
{
    options.AddPolicy("Default", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
            return;
        }

        policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("mfa-enrollment-password", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ??
                context.User.FindFirst("sub")?.Value ??
                context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        await NeverfadePos.Api.Common.ApiErrorWriter.WriteAsync(
            context.HttpContext, StatusCodes.Status429TooManyRequests,
            "MFA_RATE_LIMIT", "Terlalu banyak percobaan. Coba lagi nanti.");
    };
});

builder.Services.AddHttpContextAccessor();

builder.Services.Configure<XenditOptions>(builder.Configuration.GetSection("Xendit"));
builder.Services.Configure<MidtransSandboxOptions>(builder.Configuration.GetSection("Midtrans:Sandbox"));
builder.Services.AddHttpClient<IMidtransSandboxProvider, MidtransSandboxProvider>(client =>
    client.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.Configure<PaymentModeOptions>(builder.Configuration.GetSection("Payments"));
builder.Services.Configure<WahaOptions>(builder.Configuration.GetSection("Waha"));
builder.Services.AddSingleton<IPaymentModeGate, PaymentModeGate>();

builder.Services.AddHttpClient<IXenditPaymentProvider, XenditPaymentProvider>(client =>
{
    client.BaseAddress = new Uri("https://api.xendit.co/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHttpClient<IXenditSandboxSimulator, XenditSandboxSimulator>(client =>
{
    client.BaseAddress = new Uri("https://api.xendit.co/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHttpClient<IWahaClient, WahaClient>((services, client) =>
{
    var options = services
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<WahaOptions>>()
        .Value;
    var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl)
        ? "http://waha:3000/"
        : options.BaseUrl.Trim();

    if (!baseUrl.EndsWith("/", StringComparison.Ordinal))
    {
        baseUrl += "/";
    }

    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(20);
});

builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<PlatformCurrentUser>();
builder.Services.AddScoped<TenantExecutionContext>();
builder.Services.AddScoped<ITenantExecutionContext>(services => services.GetRequiredService<TenantExecutionContext>());
builder.Services.AddScoped<ITrustedTenantExecutionScope>(services => services.GetRequiredService<TenantExecutionContext>());
builder.Services.AddScoped<OutletExecutionContext>();
builder.Services.AddScoped<IOutletExecutionContext>(services => services.GetRequiredService<OutletExecutionContext>());
builder.Services.AddScoped<IOutletExecutionScope>(services => services.GetRequiredService<OutletExecutionContext>());

builder.Services.AddScoped<TenantContextService>();
builder.Services.AddScoped<ITenantContextService>(services => services.GetRequiredService<TenantContextService>());
builder.Services.AddScoped<ITenantCapabilityService>(services => services.GetRequiredService<TenantContextService>());
builder.Services.AddScoped<NeverfadePos.Api.Services.Onboarding.ITenantOnboardingService, NeverfadePos.Api.Services.Onboarding.TenantOnboardingService>();

builder.Services.AddScoped<IJwtService, JwtService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddSingleton<MfaSecretProtector>();
builder.Services.AddScoped<MfaService>();
builder.Services.AddScoped<IPlatformJwtService, PlatformJwtService>();
builder.Services.AddScoped<IPlatformAuthService, PlatformAuthService>();
builder.Services.AddScoped<PlatformUserBootstrapService>();
builder.Services.AddScoped<TenantProvisioningService>();
builder.Services.AddScoped<IPlatformTenantService, PlatformTenantService>();
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<IOutletService, OutletService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IKaryawanService, KaryawanService>();
builder.Services.AddScoped<IStockHistoryService, StockHistoryService>();
builder.Services.AddScoped<NeverfadePos.Api.Services.Stock.IStockBalanceService,
    NeverfadePos.Api.Services.Stock.StockBalanceService>();
builder.Services.AddScoped<IJobService, JobService>();
builder.Services.AddScoped<OpsAlertScanner>();
if (builder.Configuration.GetValue<bool>("OpsAlerts:Enabled"))
    builder.Services.AddHostedService<OpsAlertWorker>();
builder.Services.AddScoped<IAbsensiService, AbsensiService>();
builder.Services.AddScoped<IAttendanceManagementService, AttendanceManagementService>();
builder.Services.AddScoped<SharedPosSecurity>();
builder.Services.AddScoped<ISharedPosJwtService, SharedPosJwtService>();
builder.Services.AddScoped<IEmployeeSharedAccessService, EmployeeSharedAccessService>();
builder.Services.AddScoped<ISharedPosService, SharedPosService>();
builder.Services.AddScoped<ILaporanService, LaporanService>();
builder.Services.AddScoped<ITransactionService, TransactionService>();
builder.Services.AddScoped<NeverfadePos.Api.Services.Sales.ISaleQuoteService, NeverfadePos.Api.Services.Sales.SaleQuoteService>();
builder.Services.AddScoped<NeverfadePos.Api.Services.Sales.IQuoteCashSaleService, NeverfadePos.Api.Services.Sales.QuoteCashSaleService>();
builder.Services.AddScoped<IWhatsAppSenderResolver, WhatsAppSenderResolver>();
builder.Services.AddScoped<IWhatsAppReceiptService, WhatsAppReceiptService>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<ISandboxQrisQaService, SandboxQrisQaService>();
builder.Services.AddScoped<ITenantFinanceService, TenantFinanceService>();
builder.Services.AddScoped<IPlatformWithdrawalService, PlatformWithdrawalService>();
builder.Services.AddScoped<IRestaurantService, RestaurantService>();
builder.Services.AddScoped<ILaundryService, LaundryService>();
builder.Services.AddScoped<IRetailCatalogService, RetailCatalogService>();
builder.Services.AddScoped<IRetailSaleResolver, RetailSaleResolver>();
builder.Services.AddScoped<IRetailPriceOverridePolicyService, RetailPriceOverridePolicyService>();
builder.Services.AddScoped<IRetailReturnService, RetailReturnService>();
builder.Services.AddScoped<NeverfadePos.Api.Services.Users.IUserService, NeverfadePos.Api.Services.Users.UserService>();

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var principal = context.Principal;
                var tenantId = principal?.FindFirst("tenant_id")?.Value;
                var userId = principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ??
                             principal?.FindFirst("sub")?.Value;
                var role = principal?.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ??
                           principal?.FindFirst("role")?.Value;
                var rawTokenVersion = principal?.FindFirst("token_version")?.Value;
                var tokenVersion = long.TryParse(rawTokenVersion, out var version) && version >= 0
                    ? version : 0;

                if (principal?.HasClaim("scope", "tenant") != true ||
                    !Guid.TryParse(tenantId, out var parsedTenantId) ||
                    parsedTenantId == Guid.Empty ||
                    !Guid.TryParse(userId, out var parsedUserId) ||
                    parsedUserId == Guid.Empty ||
                    role is not ("owner" or "admin" or "kasir" or "dapur" or "laundry_operator"))
                {
                    context.Fail("Invalid tenant identity.");
                    return;
                }

                // A signed JWT is not authorization after suspension, deactivation or role changes.
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var userValid = await db.Users.IgnoreQueryFilters().AsNoTracking().AnyAsync(
                    x => x.Id == parsedUserId && x.TenantId == parsedTenantId &&
                         x.Active && x.Role == role && x.TokenVersion == tokenVersion,
                    context.HttpContext.RequestAborted);
                // Existing TenantStatusMiddleware retains its documented 403 on suspension.
                if (!userValid)
                    context.Fail("Tenant user session has been revoked.");
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                await NeverfadePos.Api.Common.ApiErrorWriter.WriteAsync(
                    context.HttpContext, StatusCodes.Status401Unauthorized,
                    "AUTHENTICATION_REQUIRED", "Autentikasi diperlukan atau sesi sudah berakhir.");
            },
            OnForbidden = async context =>
            {
                await NeverfadePos.Api.Common.ApiErrorWriter.WriteAsync(
                    context.HttpContext, StatusCodes.Status403Forbidden,
                    "PERMISSION_DENIED", "Akun ini tidak memiliki izin untuk tindakan tersebut.");
            }
        };
    })
    .AddJwtBearer(PlatformAuthConstants.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = platformJwtIssuer,
            ValidAudience = platformJwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(platformJwtKey))
        };

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (context.Principal?.HasClaim(claim => claim.Type == "tenant_id") == true)
                    context.Fail("Platform token must not contain tenant_id.");
                return Task.CompletedTask;
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                await NeverfadePos.Api.Common.ApiErrorWriter.WriteAsync(
                    context.HttpContext, StatusCodes.Status401Unauthorized,
                    "PLATFORM_AUTHENTICATION_REQUIRED", "Autentikasi platform diperlukan.");
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(PlatformAuthConstants.AuthorizationPolicy, policy =>
    {
        policy.AddAuthenticationSchemes(PlatformAuthConstants.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(PlatformAuthConstants.ScopeClaim, PlatformAuthConstants.PlatformScope);
        policy.RequireRole(PlatformAuthConstants.SuperAdminRole);
        policy.RequireAssertion(context => !context.User.HasClaim(claim => claim.Type == "tenant_id"));
    });
});

var app = builder.Build();

_ = app.Services.GetRequiredService<IPaymentModeGate>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.UseHttpsRedirection();
app.UseMiddleware<ExceptionMiddleware>();
app.UseRouting();
app.UseCors("Default");
app.UseAuthentication();
app.UseRateLimiter();
app.UseMiddleware<NeverfadePos.Api.Middleware.OperatorAccessMiddleware>();
app.UseMiddleware<TenantStatusMiddleware>();
app.UseMiddleware<SharedPosSessionMiddleware>();
app.UseAuthorization();

await NeverfadePos.Api.Data.Seed.SeedData.InitializeAsync(app.Services, app.Configuration, app.Environment);

await using (var bootstrapScope = app.Services.CreateAsyncScope())
{
    await bootstrapScope.ServiceProvider
        .GetRequiredService<PlatformUserBootstrapService>()
        .InitializeAsync();
}

app.MapControllers();
app.Run();

public partial class Program;