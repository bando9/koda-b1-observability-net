using KodaStore.Infrastructure.Persistence;
using Scalar.AspNetCore;
using KodaStore.Api.Files;
using KodaStore.Api.Middlewares;
using KodaStore.Application.Repositories;
using KodaStore.Application.Services;
using Microsoft.EntityFrameworkCore;
using KodaStore.Infrastructure.Seeding;
using KodaStore.Infrastructure.Repositories;
using KodaStore.Infrastructure;
using KodaStore.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using KodaStore.Application.Common;
using Polly.CircuitBreaker;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails(
    option =>
    {
        option.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Instance ??= context.HttpContext.Request.Path.Value;

            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
        };
    }
);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(
        name: "sql-server",
        tags: new[] { "ready" }
    );


builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var jwtOption = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
            ?? throw new InvalidOperationException("Konfigurasi JWT belum tersedia");

if(string.IsNullOrWhiteSpace(jwtOption.Issuer)) 
        throw new InvalidOperationException("Jwt: Issuer must be present.");
if(string.IsNullOrWhiteSpace(jwtOption.Audience)) 
        throw new InvalidOperationException("Jwt: Audience must be present.");
if(jwtOption.AccessTokenMinutes is < 1 or > 60) 
        throw new InvalidOperationException("Jwt: Access Token Minutes antara 1-60 detik.");

byte[] signingKeyBytes;
try
{
    signingKeyBytes = Convert.FromBase64String(jwtOption.SigningKeyBase64);
}
catch (FormatException e)
{
    throw new InvalidOperationException("Jwt: SigningKeyBase64 tidak menggunakan Base 64 yang valid",e);
}

// HS256
if(signingKeyBytes.Length < 32) throw new InvalidOperationException("Jwt signing key minimal 32 byte");
 


// // Service
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<IProductImageStorage, LocalProductImageStorage>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<IProductQueryService, ProductQueryService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();


builder.Services.AddInfrastructure(builder.Configuration);

var connectionString = builder.Configuration.GetConnectionString("ecommercedb") 
    ?? throw new InvalidOperationException("ga bisa koneksi, belum konfigurasi");

// Membaca daftar origin di env.Development
var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

// Daftarkan Configuration CORS
builder.Services.AddCors(option =>
{
    option.AddPolicy("ReactClient", policy =>
    {
        policy.WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .WithExposedHeaders(CorrelationIdMiddleware.HeaderName)
        .AllowCredentials();
    });
});


builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseSqlServer(connectionString)
        .UseSeeding((context, _) =>
        {
            ProductSeedData.Seed(context);
             OrderSeedData.Seed(context);
        })
        .UseAsyncSeeding(async (context,_,ct) =>
        {
            await ProductSeedData.SeedAsync(context,ct);
            await OrderSeedData.SeedAsync(context,ct);
        });

});

builder.Services.AddRateLimiter(option =>
{
    option.AddPolicy("auth-login", context=>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"login: {ip}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit=5, // 5x
                Window=TimeSpan.FromMinutes(3), // kena softbanned 3 menit
                QueueLimit=0,
                AutoReplenishment=true
            }
        );
    });

    option.AddPolicy("auth-register", context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"register: {ip}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit=5,
                Window=TimeSpan.FromMinutes(10),
                QueueLimit=0,
                AutoReplenishment=true
            }
        );  
    });

    // Refresh halaman
    option.AddPolicy("auth-refresh", context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"refresh: {ip}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit=10,
                Window=TimeSpan.FromMinutes(2),
                QueueLimit=0,
                AutoReplenishment=true
            }
        );  
    });
    
});


// *Authentication
builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(option =>
{
    option.MapInboundClaims = false;
    option.IncludeErrorDetails = false;
    option.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwtOption.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtOption.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
        RequireSignedTokens = true,
        ValidAlgorithms = [
            SecurityAlgorithms.HmacSha256
        ],
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.Zero,
        NameClaimType = JwtRegisteredClaimNames.Sub,
        RoleClaimType = "role"
    };
});


// *Authorization
builder.Services.AddAuthorization();

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddHttpClient("Shipping", client =>
    {
        var baseUrl = builder.Configuration["ExternalServices:Shipping:BaseUrl"];

        client.BaseAddress = new Uri(baseUrl ?? throw new InvalidOperationException("Shipping base url blm tersedia"));

        client.Timeout = Timeout.InfiniteTimeSpan;
    }).AddStandardResilienceHandler(option =>
    {
        // *TIMEOUT
        option.TotalRequestTimeout.Timeout=TimeSpan.FromSeconds(12);

        // *RETRY
        option.AttemptTimeout.Timeout =
            TimeSpan.FromSeconds(3);
        option.Retry.MaxRetryAttempts = 2;
        option.Retry.Delay =
            TimeSpan.FromMilliseconds(500);
        option.Retry.UseJitter = true;
        option.Retry.DisableForUnsafeHttpMethods();

        // *Circuit
        option.CircuitBreaker.FailureRatio = 0.5;
        option.CircuitBreaker.MinimumThroughput = 4;
        option.CircuitBreaker.SamplingDuration =
            TimeSpan.FromSeconds(20);
        option.CircuitBreaker.BreakDuration =
            TimeSpan.FromSeconds(10);
    });
}



var app = builder.Build();
app.UseExceptionHandler();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapGet("api/v1/demo/shipping", async Task<IResult>(
        string? scenario, IHttpClientFactory factory, ILoggerFactory loggerFactory, CancellationToken ct
    ) =>
    {
        var logger = loggerFactory.CreateLogger("KodaStore.Shipping");

        using var client = factory.CreateClient("Shipping");
        try
        {
            var path = "/shipping/quote?scenario=" + Uri.EscapeDataString(scenario ?? "normal");

            using var response = await client.GetAsync(path, ct);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Shipping returned {StatusCode}",(int)response.StatusCode);

                return Results.Problem(title:"Shipping unavailable", statusCode: 503);
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return Results.Content(body, "application/json");
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Shipping request time out");

            return Results.Problem(
                title: "Shipping time out",
                statusCode: 504
            );
        }
        catch (BrokenCircuitException)
        {
            logger.LogWarning("Shipping circuit broker is open");

            return Results.Problem(
                title: "Shipping temporarily unavailable",
                statusCode: 503
            );
        }
        catch (HttpRequestException e)
        {
            logger.LogWarning(e, "Shipping connection failed");

            return Results.Problem(
                title: "Shipping connection failed",
                statusCode: 503
            );
        }
    }).AllowAnonymous();


    using var scope = app.Services.CreateScope();

    var roleManager = scope.ServiceProvider
        .GetRequiredService<RoleManager<IdentityRole<Guid>>>();

    var userManager = scope.ServiceProvider
        .GetRequiredService<UserManager<AppUser>>();

    var bootstrapAdminEmail = app.Configuration[
        "RoleBootstrap:AdminEmail"];

    await RoleSeedData.SeedAsync(
        roleManager,
        userManager,
        bootstrapAdminEmail);
        
    app.MapOpenApi();

    app.MapScalarApiReference("/api");

    app.UseSwaggerUI(options => // UseSwaggerUI is called only in Development.
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Koda Store API v1");
        options.RoutePrefix = "swagger";

        options.DocumentTitle = "Koda Store | API Documentation";

        options.EnableFilter();
    });
}


app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestTimingMiddleware>();


app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

// *apply cors ReactClient policy
app.UseMiddleware<RequestTimingMiddleware>();
app.UseCors("ReactClient");

app.UseAuthentication();
app.UseAuthorization();

app.UseRateLimiter();
 

app.MapHealthChecks(
    "/health/live",
    new HealthCheckOptions
    {
        Predicate = _ => false
    }
    ).AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();


app.MapControllers();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();