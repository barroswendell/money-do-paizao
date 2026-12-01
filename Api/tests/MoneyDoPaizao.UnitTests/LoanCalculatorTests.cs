using MoneyDoPaizao.Application.Services;
using MoneyDoPaizao.Domain.Entities;
using MoneyDoPaizao.Domain.Enums;

namespace MoneyDoPaizao.UnitTests;

public sealed class LoanCalculatorTests
{
    [Theory]
    [InlineData(9, 0, 40, 140)]
    [InlineData(10, 0, 40, 140)]
    [InlineData(11, 1, 50, 150)]
    [InlineData(12, 2, 60, 160)]
    [InlineData(13, 3, 70, 170)]
    public void CalculatesTheHundredReaisExampleWithoutCompounding(int day, int daysLate, int interest, int total)
    {
        var loan = Loan.Create(Guid.NewGuid(), Guid.NewGuid(), 100m, 10, 40m, 10m,
            new DateOnly(2026, 11, 10), new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc));

        var result = LoanCalculator.Calculate(loan, new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Utc));

        Assert.Equal(daysLate, result.DaysLate);
        Assert.Equal(interest, result.InterestDue);
        Assert.Equal(total, result.TotalDue);
    }

    [Theory]
    [InlineData(10, 0, 120, 420)]
    [InlineData(11, 1, 130, 430)]
    [InlineData(12, 2, 140, 440)]
    [InlineData(13, 3, 150, 450)]
    public void AddsTheFixedAmountForEachDayAfterTheDueDate(
        int day, int daysLate, int interestDue, int totalDue)
    {
        var loan = CreateLoan(new DateOnly(2026, 11, 10), 10m);

        var result = LoanCalculator.Calculate(loan, new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Utc));

        Assert.Equal(daysLate, result.DaysLate);
        Assert.Equal(interestDue, result.InterestDue);
        Assert.Equal(totalDue, result.TotalDue);
    }

    [Fact]
    public void ContinuesToCountAcrossMonthsUsingTheBrazilianCalendar()
    {
        var loan = CreateLoan(new DateOnly(2026, 10, 31), 10.25m);

        var beforeMidnight = LoanCalculator.Calculate(loan, new DateTime(2026, 11, 1, 2, 59, 0, DateTimeKind.Utc));
        var afterMidnight = LoanCalculator.Calculate(loan, new DateTime(2026, 11, 1, 3, 0, 0, DateTimeKind.Utc));

        Assert.Equal(0, beforeMidnight.DaysLate);
        Assert.Equal(1, afterMidnight.DaysLate);
        Assert.Equal(130.25m, afterMidnight.InterestDue);
    }

    [Fact]
    public void ChargesOnlyThePrincipalUntilTheNextCycleWhenInterestHasBeenPaid()
    {
        var loan = CreateLoan(new DateOnly(2026, 11, 10), 10m);
        var paymentDate = new DateTime(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
        loan.Payments.Add(LoanPayment.Create(loan.AccountId, loan.Id, LoanPaymentType.InterestOnly, 140m, 140m, 0m, paymentDate));
        loan.ScheduleDueDate(new DateOnly(2026, 12, 10));

        var settledCycle = LoanCalculator.Calculate(loan, paymentDate);
        var nextCycle = LoanCalculator.Calculate(loan, paymentDate.AddMonths(1));

        Assert.Equal(0m, settledCycle.InterestDue);
        Assert.Equal(300m, settledCycle.TotalDue);
        Assert.Equal(2, nextCycle.DaysLate);
        Assert.Equal(140m, nextCycle.InterestDue);
    }

    [Fact]
    public void KeepsTheRecordedSettlementAmountsAfterTheLoanHasBeenPaid()
    {
        var loan = CreateLoan(new DateOnly(2026, 11, 10), 10m);
        var paymentDate = new DateTime(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
        loan.Payments.Add(LoanPayment.Create(loan.AccountId, loan.Id, LoanPaymentType.Full, 440m, 140m, 300m, paymentDate));
        loan.MarkAsPaid();

        var result = LoanCalculator.Calculate(loan, paymentDate.AddMonths(2));

        Assert.Equal(0, result.DaysLate);
        Assert.Equal(140m, result.InterestDue);
        Assert.Equal(440m, result.TotalDue);
    }

    private static Loan CreateLoan(DateOnly dueDate, decimal dailyInterest) =>
        Loan.Create(Guid.NewGuid(), Guid.NewGuid(), 300m, dueDate.Day, 40m, dailyInterest,
            dueDate, new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));
}
