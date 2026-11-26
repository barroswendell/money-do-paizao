using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MoneyDoPaizao.Application.Interfaces;
using MoneyDoPaizao.Application.Services;
using MoneyDoPaizao.Infrastructure.Persistence;
using MoneyDoPaizao.Infrastructure.Repositories;
using MoneyDoPaizao.Infrastructure.Security;
using MoneyDoPaizao.Api.Middleware;
using MoneyDoPaizao.Api.Security;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

var jwtKey = builder.Configuration["Jwt:Key"]
             ?? throw new InvalidOperationException("Jwt:Key não foi configurada.");

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCors(options =>
{
    options.AddPolicy("Development", policy =>
    {
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
    });
});

builder.Services.AddDbContext<MoneyDoPaizaoDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
        .UseSnakeCaseNamingConvention());

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAuditActor, RequestAuditActor>();
builder.Services.AddScoped<IManagedRecordStore, ManagedRecordStore>();
builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<IAppearanceService, AppearanceService>();
builder.Services.AddScoped<IAccountModuleRepository, AccountModuleRepository>();
builder.Services.AddScoped<ICustomerRepository, CustomerRepository>();
builder.Services.AddScoped<ILoanRepository, LoanRepository>();
builder.Services.AddScoped<IPasswordHasher, PasswordHasherService>();
builder.Services.AddScoped<ITokenService, JwtTokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<ILoanService, LoanService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<IPartyRepository, PartyRepository>();
builder.Services.AddScoped<IPersonalFinanceRepository, PersonalFinanceRepository>();
builder.Services.AddScoped<IPartyService, PartyService>();
builder.Services.AddScoped<IPersonalFinanceService, PersonalFinanceService>();
builder.Services.AddScoped<IAccountModuleService, AccountModuleService>();
builder.Services.AddScoped<IProductRepository, ProductRepository>();
builder.Services.AddScoped<ISaleRepository, SaleRepository>();
builder.Services.AddScoped<ISalesService, SalesService>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],
            ValidateLifetime = true,
            RoleClaimType = System.Security.Claims.ClaimTypes.Role
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseCors("Development");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/db", async (
    MoneyDoPaizaoDbContext context,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var connected = await context.Database.CanConnectAsync(cancellationToken);
        if (!connected)
        {
            logger.LogError("Health check do banco falhou: não foi possível conectar ao PostgreSQL.");
            return Results.Json(
                new { status = "error", database = "unavailable" },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        _ = await context.RecordAudits.AnyAsync(cancellationToken);
        _ = await context.Loans.Select(loan => new { loan.LateDailyInterestAmount, loan.NextDueDate })
            .FirstOrDefaultAsync(cancellationToken);
        logger.LogInformation("Health check do banco concluído com sucesso.");
        return Results.Ok(new { status = "ok", database = "connected", loanDailyInterestUnit = "BRL" });
    }
    catch (Exception exception)
    {
        logger.LogError(exception, "Health check do banco falhou com exceção.");
        return Results.Json(
            new { status = "error", database = "unavailable" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    try
    {
        logger.LogInformation("Iniciando inicialização do banco de dados.");
        var createdApplicationTables = await DatabaseSeeder.InitializeAsync(scope.ServiceProvider, app.Configuration);
        logger.LogInformation(
            createdApplicationTables
                ? "Tabelas do aplicativo criadas no schema public."
                : "Tabelas do aplicativo já estavam disponíveis no schema public.");
        logger.LogInformation("Inicialização do banco de dados concluída.");
    }
    catch (Exception exception)
    {
        logger.LogCritical(exception, "Falha ao inicializar o banco de dados. A API subirá, mas operações que consultam o banco poderão falhar.");
    }
}

app.Run();

public partial class Program;
