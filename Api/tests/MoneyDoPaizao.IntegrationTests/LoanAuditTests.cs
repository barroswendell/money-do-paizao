using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MoneyDoPaizao.Application.Interfaces;
using MoneyDoPaizao.Domain.Entities;
using MoneyDoPaizao.Domain.Enums;
using MoneyDoPaizao.Infrastructure.Persistence;

namespace MoneyDoPaizao.IntegrationTests;

public sealed class LoanAuditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DailyCorrectionRecordsActorOldAndNewAmountsAndRecalculatedBalance(bool changeOtherTerms)
    {
        var actor = new Actor();
        await using var context = Context(actor);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")));
        var loan = Loan.Create(Guid.NewGuid(), Guid.NewGuid(), 100m, today.AddDays(-3).Day, 40m, 20m,
            today.AddDays(-3), DateTime.UtcNow.AddMonths(-2));
        loan.Payments.Add(LoanPayment.Create(loan.AccountId, loan.Id, LoanPaymentType.InterestOnly,
            40m, 40m, 0m, DateTime.UtcNow.AddMonths(-1)));
        context.Attach(loan);

        loan.Update(loan.CustomerId, changeOtherTerms ? 200m : 100m, loan.DueDay, 40m, 10m, "Diário corrigido");
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.RecordAudits.Local);
        Assert.Equal("Edited", audit.Action);
        Assert.Equal(loan.Id, audit.RecordId);
        Assert.Equal(loan.AccountId, audit.AccountId);
        Assert.Equal(actor.Current.Id, audit.UserId);
        Assert.Equal(actor.Current.Name, audit.UserName);
        Assert.True(audit.OccurredAtUtc >= DateTime.UtcNow.AddMinutes(-1));
        using var changes = JsonDocument.Parse(audit.Changes);
        var fields = changes.RootElement.EnumerateArray().ToDictionary(item => item.GetProperty("field").GetString()!);
        AssertChange(fields, "LateDailyInterestAmount", 20m, 10m);
        AssertChange(fields, "InterestDue", 100m, changeOtherTerms ? 110m : 70m);
        AssertChange(fields, "TotalDue", 200m, changeOtherTerms ? 310m : 170m);
        Assert.Equal(40m, Assert.Single(loan.Payments).Amount);
    }

    [Fact]
    public async Task EditingNotesStillCreatesHistoryWithoutArtificialBalanceChanges()
    {
        await using var context = Context(new Actor());
        var loan = Loan.Create(Guid.NewGuid(), Guid.NewGuid(), 100m, 10, 40m, 10m,
            new DateOnly(2026, 11, 10), DateTime.UtcNow.AddMonths(-2));
        context.Attach(loan);

        loan.Update(loan.CustomerId, 100m, 10, 40m, 10m, "Observação atualizada");
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.RecordAudits.Local);
        using var changes = JsonDocument.Parse(audit.Changes);
        var change = Assert.Single(changes.RootElement.EnumerateArray());
        Assert.Equal("Notes", change.GetProperty("field").GetString());
        Assert.Equal("Observação atualizada", change.GetProperty("after").GetString());
    }

    private static void AssertChange(Dictionary<string, JsonElement> fields, string name, decimal before, decimal after)
    {
        Assert.Equal(before, fields[name].GetProperty("before").GetDecimal());
        Assert.Equal(after, fields[name].GetProperty("after").GetDecimal());
    }

    private static MoneyDoPaizaoDbContext Context(Actor actor) => new(
        new DbContextOptionsBuilder<MoneyDoPaizaoDbContext>()
            .UseNpgsql("Host=localhost;Database=unused_audit_test")
            .AddInterceptors(new SkipDatabaseWrite())
            .Options, actor);

    private sealed class Actor : IAuditActor
    {
        public AuditActor Current { get; } = new(Guid.NewGuid(), "Operador de teste");
    }

    // Exercise the real change tracker and audit capture without connecting to a database.
    private sealed class SkipDatabaseWrite : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
    }
}
