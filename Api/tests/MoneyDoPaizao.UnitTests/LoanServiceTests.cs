using MoneyDoPaizao.Application.Exceptions;
using MoneyDoPaizao.Application.Interfaces;
using MoneyDoPaizao.Application.Loans;
using MoneyDoPaizao.Application.Services;
using MoneyDoPaizao.Domain.Entities;
using MoneyDoPaizao.Domain.Enums;

namespace MoneyDoPaizao.UnitTests;

public sealed class LoanServiceTests
{
    [Theory]
    [InlineData(false, 10, 70, 170)]
    [InlineData(true, 10, 70, 170)]
    [InlineData(true, 0, 40, 140)]
    public async Task CorrectingDailyInterestRecalculatesAllUnpaidLateDays(
        bool hasPreviousPayment, int dailyAmount, int expectedInterest, int expectedTotal)
    {
        var loan = CreateOverdueLoan();
        if (hasPreviousPayment) AddPreviousPayment(loan);
        var previousPayments = loan.Payments.ToArray();
        var dueDate = loan.NextDueDate;

        var result = await Service(loan).UpdateAsync(loan.AccountId, loan.Id, Request(loan) with
        {
            LateDailyInterestAmount = dailyAmount,
            Notes = "Diário corrigido"
        });

        Assert.NotNull(result);
        Assert.Equal(3, result.DaysLate);
        Assert.Equal(expectedInterest, result.InterestDue);
        Assert.Equal(expectedTotal, result.TotalDue);
        Assert.Equal(dueDate, result.DueDate);
        Assert.Equal(previousPayments, loan.Payments.ToArray());
        Assert.Equal("Diário corrigido", result.Notes);
        Assert.Equal(hasPreviousPayment ? 40m : 0m, result.PaidInterest);
    }

    [Fact]
    public async Task PayingInterestSettlesMonthlyAndDailyChargesAndRenewsTheCycle()
    {
        var loan = CreateOverdueLoan();
        var service = Service(loan);
        await service.UpdateAsync(loan.AccountId, loan.Id, Request(loan) with { LateDailyInterestAmount = 10m });

        var result = await service.RegisterPaymentAsync(loan.AccountId, loan.Id, new("InterestOnly"));

        var payment = Assert.Single(result.Payments);
        Assert.Equal(70m, payment.Amount);
        Assert.Equal(70m, payment.InterestAmount);
        Assert.Equal(0m, payment.PrincipalAmount);
        Assert.Equal("Active", result.Status);
        Assert.Equal(0, result.DaysLate);
        Assert.Equal(0m, result.InterestDue);
        Assert.Equal(100m, result.TotalDue);
        Assert.True(result.DueDate > BusinessToday());

        // Editing the daily amount must not restore charges in a month already settled.
        var corrected = await service.UpdateAsync(loan.AccountId, loan.Id, Request(loan) with { LateDailyInterestAmount = 20m });
        Assert.Equal(0m, corrected!.InterestDue);
        Assert.Equal(70m, Assert.Single(corrected.Payments).Amount);
        var nextDueDate = result.DueDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        Assert.Equal(140m, LoanCalculator.Calculate(loan, nextDueDate).TotalDue);
        Assert.Equal(180m, LoanCalculator.Calculate(loan, nextDueDate.AddDays(2)).TotalDue);
    }

    [Fact]
    public async Task FullPaymentPreservesTheRecordedSettlement()
    {
        var loan = CreateOverdueLoan();
        var service = Service(loan);
        await service.UpdateAsync(loan.AccountId, loan.Id, Request(loan) with { LateDailyInterestAmount = 10m });

        var result = await service.RegisterPaymentAsync(loan.AccountId, loan.Id, new("Full"));

        Assert.Equal("Paid", result.Status);
        var payment = Assert.Single(result.Payments);
        Assert.Equal(170m, payment.Amount);
        Assert.Equal(100m, payment.PrincipalAmount);
        Assert.Equal(70m, payment.InterestAmount);
        await Assert.ThrowsAsync<BusinessValidationException>(() => service.UpdateAsync(loan.AccountId, loan.Id,
            Request(loan) with { LateDailyInterestAmount = 20m }));
        Assert.Equal(170m, LoanCalculator.Calculate(loan, DateTime.UtcNow.AddMonths(2)).TotalDue);
        var annotated = await service.UpdateAsync(loan.AccountId, loan.Id, Request(loan) with { Notes = "Quitado" });
        Assert.Equal("Quitado", annotated!.Notes);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("principal")]
    [InlineData("dueDay")]
    [InlineData("monthlyRate")]
    public async Task ExistingPaymentsContinueToProtectOtherLoanTerms(string field)
    {
        var loan = CreateOverdueLoan();
        AddPreviousPayment(loan);
        var request = field switch
        {
            "customer" => Request(loan) with { CustomerId = Guid.NewGuid() },
            "principal" => Request(loan) with { PrincipalAmount = 200m },
            "dueDay" => Request(loan) with { DueDay = loan.DueDay == 1 ? 2 : 1 },
            _ => Request(loan) with { MonthlyInterestRatePercent = 50m }
        };

        await Assert.ThrowsAsync<BusinessValidationException>(() => Service(loan).UpdateAsync(loan.AccountId, loan.Id, request));
        Assert.Equal(100m, loan.PrincipalAmount);
        Assert.Equal(40m, loan.MonthlyInterestRatePercent);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1.001)]
    public async Task RejectsInvalidDailyAmounts(double amount)
    {
        var loan = CreateOverdueLoan();
        await Assert.ThrowsAsync<BusinessValidationException>(() => Service(loan).UpdateAsync(loan.AccountId, loan.Id,
            Request(loan) with { LateDailyInterestAmount = (decimal)amount }));
    }

    private static DateOnly BusinessToday() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")));

    private static Loan CreateOverdueLoan()
    {
        var dueDate = BusinessToday().AddDays(-3);
        var loan = Loan.Create(Guid.NewGuid(), Guid.NewGuid(), 100m, dueDate.Day, 40m, 20m,
            dueDate, DateTime.UtcNow.AddMonths(-2));
        loan.AttachCustomer(Customer.Create(loan.AccountId, ProductModule.Loans, "Cliente de teste", false, null, "11999999999"));
        return loan;
    }

    private static void AddPreviousPayment(Loan loan) => loan.Payments.Add(
        LoanPayment.Create(loan.AccountId, loan.Id, LoanPaymentType.InterestOnly, 40m, 40m, 0m, DateTime.UtcNow.AddMonths(-1)));

    private static LoanCreateRequest Request(Loan loan) => new(loan.CustomerId, loan.PrincipalAmount,
        loan.DueDay, loan.MonthlyInterestRatePercent, loan.LateDailyInterestAmount, loan.Notes);

    private static LoanService Service(Loan loan) => new(new LoanRepository(loan), null!, new RecordStore(loan));

    private sealed class RecordStore(Loan loan) : IManagedRecordStore
    {
        public async Task<T?> ChangeAsync<T>(Guid accountId, ProductModule module, Guid id, Func<T, Task> change,
            CancellationToken cancellationToken) where T : class, IManagedRecord
        {
            Assert.Equal(loan.AccountId, accountId);
            Assert.Equal(ProductModule.Loans, module);
            Assert.Equal(loan.Id, id);
            await change((T)(object)loan);
            return (T)(object)loan;
        }

        public Task<bool> DeactivateAsync(Guid accountId, ProductModule module, RecordKind kind, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<RecordAudit>> GetHistoryAsync(Guid accountId, ProductModule module, RecordKind? kind,
            Guid? recordId, int offset, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class LoanRepository(Loan loan) : ILoanRepository
    {
        public Task<Loan?> RegisterPaymentAsync(Guid accountId, Guid id, Func<Loan, LoanPayment?> registerPayment, CancellationToken cancellationToken = default)
        {
            var payment = registerPayment(loan);
            if (payment is not null) loan.Payments.Add(payment);
            return Task.FromResult<Loan?>(loan);
        }

        public Task<IReadOnlyList<Loan>> GetAllAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AddAsync(Loan loan, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LoanPaymentAttachment?> GetPaymentReceiptAsync(Guid accountId, Guid id, Guid paymentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
