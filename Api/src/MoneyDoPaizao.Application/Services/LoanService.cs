using MoneyDoPaizao.Application.Exceptions;
using MoneyDoPaizao.Application.Interfaces;
using MoneyDoPaizao.Application.Loans;
using MoneyDoPaizao.Domain.Entities;
using MoneyDoPaizao.Domain.Enums;

namespace MoneyDoPaizao.Application.Services;

public sealed class LoanService(
    ILoanRepository loanRepository,
    ICustomerRepository customerRepository,
    IManagedRecordStore records) : ILoanService
{
    public async Task<LoanResponse> CreateAsync(Guid accountId, LoanCreateRequest request, CancellationToken cancellationToken = default)
    {
        var dailyInterest = Validate(request);
        var customer = await FindCustomerAsync(accountId, request.CustomerId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = LoanCalculator.BusinessDate(now);
        var dueDate = LoanCalculator.DueDateInMonth(today, request.DueDay);
        if (dueDate < today)
        {
            dueDate = LoanCalculator.DueDateInMonth(today.AddMonths(1), request.DueDay);
        }
        var loan = Loan.Create(accountId, request.CustomerId, request.PrincipalAmount, request.DueDay,
            request.MonthlyInterestRatePercent, dailyInterest, dueDate, now, request.Notes);
        loan.AttachCustomer(customer);

        await loanRepository.AddAsync(loan, cancellationToken);
        await loanRepository.SaveChangesAsync(cancellationToken);
        return Map(loan, now);
    }

    public async Task<LoanResponse?> UpdateAsync(Guid accountId, Guid id, LoanCreateRequest request, CancellationToken cancellationToken = default)
    {
        var loan = await records.ChangeAsync<Loan>(accountId, ProductModule.Loans, id, async current =>
        {
            var dailyInterest = Validate(request);
            var termsChanged = current.CustomerId != request.CustomerId || current.PrincipalAmount != request.PrincipalAmount ||
                current.DueDay != request.DueDay || current.MonthlyInterestRatePercent != request.MonthlyInterestRatePercent;
            if (current.Status == LoanStatus.Paid && (termsChanged || current.LateDailyInterestAmount != dailyInterest))
            {
                throw new BusinessValidationException("Empréstimos finalizados permitem alterar apenas a observação.");
            }
            if (current.Payments.Count > 0 && termsChanged)
            {
                throw new BusinessValidationException("Empréstimos com pagamento registrado permitem alterar apenas os juros diários em reais e a observação.");
            }

            var customer = current.CustomerId == request.CustomerId && current.Customer is not null
                ? current.Customer : await FindCustomerAsync(accountId, request.CustomerId, cancellationToken);
            if (current.DueDay != request.DueDay)
            {
                var date = LoanCalculator.DueDateInMonth(current.NextDueDate, request.DueDay);
                var created = LoanCalculator.BusinessDate(current.CreatedAtUtc);
                current.ScheduleDueDate(date < created
                    ? LoanCalculator.DueDateInMonth(created.AddMonths(1), request.DueDay)
                    : date);
            }
            current.Update(request.CustomerId, request.PrincipalAmount, request.DueDay,
                request.MonthlyInterestRatePercent, dailyInterest, request.Notes);
            current.AttachCustomer(customer);
        }, cancellationToken);
        return loan is null ? null : Map(loan, DateTime.UtcNow);
    }

    private async Task<Customer> FindCustomerAsync(Guid accountId, Guid customerId, CancellationToken cancellationToken) =>
        await customerRepository.GetByIdAsync(accountId, ProductModule.Loans, customerId, cancellationToken)
            ?? throw new BusinessValidationException("O cliente selecionado não foi encontrado.");

    private static decimal Validate(LoanCreateRequest request)
    {
        if (request.PrincipalAmount <= 0 || request.PrincipalAmount > 9_999_999_999_999_999.99m ||
            request.PrincipalAmount != decimal.Round(request.PrincipalAmount, 2))
        {
            throw new BusinessValidationException("Informe um valor de empréstimo maior que zero, com até duas casas decimais.");
        }

        if (request.DueDay is < 1 or > 31)
        {
            throw new BusinessValidationException("O dia de vencimento deve estar entre 1 e 31.");
        }

        if (!IsRate(request.MonthlyInterestRatePercent))
        {
            throw new BusinessValidationException("Informe juros mensais entre zero e 9.999,9999, com até quatro casas decimais.");
        }
        if (request.LateDailyInterestAmount is not { } dailyInterest)
        {
            throw new BusinessValidationException("Informe o valor em reais do atraso por dia. Se o campo ainda mostra %, atualize o aplicativo.");
        }
        if (dailyInterest is < 0 or > 99_999_999_999_999_999_999.99m || dailyInterest != decimal.Round(dailyInterest, 2))
        {
            throw new BusinessValidationException("Informe um valor por dia de atraso igual ou maior que zero, com até duas casas decimais.");
        }
        if (request.Notes?.Trim().Length > 500)
        {
            throw new BusinessValidationException("A observação do empréstimo pode ter até 500 caracteres.");
        }
        return dailyInterest;
    }

    private static bool IsRate(decimal rate) => rate is >= 0 and <= 9999.9999m && decimal.Round(rate, 4) == rate;

    public async Task<IReadOnlyList<LoanResponse>> GetAllAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var loans = await loanRepository.GetAllAsync(accountId, cancellationToken);
        var now = DateTime.UtcNow;
        return loans.Select(loan => Map(loan, now)).ToList();
    }

    public async Task<LoanResponse> RegisterPaymentAsync(Guid accountId, Guid id, LoanPaymentRequest request, CancellationToken cancellationToken = default, LoanPaymentAttachment? receipt = null)
    {
        var type = request.Type.Trim().Equals("Full", StringComparison.OrdinalIgnoreCase)
            ? LoanPaymentType.Full
            : request.Type.Trim().Equals("InterestOnly", StringComparison.OrdinalIgnoreCase)
                ? LoanPaymentType.InterestOnly
                : throw new BusinessValidationException("Tipo de pagamento inválido.");

        var loan = await loanRepository.RegisterPaymentAsync(accountId, id, currentLoan =>
        {
            if (request.RequestId is not null && currentLoan.Payments.Any(payment => payment.RequestId == request.RequestId))
            {
                return null;
            }

            if (currentLoan.Status == LoanStatus.Paid)
            {
                throw new BusinessValidationException("Este empréstimo já foi finalizado.");
            }

            var now = DateTime.UtcNow;
            var calculation = LoanCalculator.Calculate(currentLoan, now);
            var fullPayment = type == LoanPaymentType.Full;
            var paymentAmount = fullPayment ? calculation.TotalDue : calculation.InterestDue;
            if (!fullPayment && paymentAmount == 0)
            {
                throw new BusinessValidationException("Este empréstimo não tem juros a pagar no momento.");
            }
            if (paymentAmount > 9_999_999_999_999_999.99m)
            {
                throw new BusinessValidationException("O total do pagamento excede o valor suportado.");
            }

            var payment = LoanPayment.Create(accountId, id, type, paymentAmount, calculation.InterestDue,
                fullPayment ? currentLoan.PrincipalAmount : 0, now, request.RequestId);

            if (receipt is not null)
            {
                payment.AttachReceipt(receipt.Name, receipt.ContentType, receipt.Content);
            }

            if (fullPayment)
            {
                currentLoan.MarkAsPaid();
            }
            else
            {
                var today = LoanCalculator.BusinessDate(now);
                var lastCoveredDate = today > calculation.DueDate ? today : calculation.DueDate;
                currentLoan.ScheduleDueDate(LoanCalculator.DueDateInMonth(lastCoveredDate.AddMonths(1), currentLoan.DueDay));
            }

            return payment;
        }, cancellationToken) ?? throw new BusinessValidationException("Empréstimo não encontrado.");
        return Map(loan, DateTime.UtcNow);
    }

    public Task<LoanPaymentAttachment?> GetPaymentReceiptAsync(Guid accountId, Guid id, Guid paymentId, CancellationToken cancellationToken = default)
    {
        return loanRepository.GetPaymentReceiptAsync(accountId, id, paymentId, cancellationToken);
    }

    private static LoanResponse Map(Loan loan, DateTime now)
    {
        var calculation = LoanCalculator.Calculate(loan, now);
        return new LoanResponse(
            loan.Id,
            loan.CustomerId,
            loan.Customer?.Name ?? "Cliente",
            loan.PrincipalAmount,
            loan.DueDay,
            loan.MonthlyInterestRatePercent,
            loan.LateDailyInterestAmount,
            calculation.DueDate,
            calculation.DaysLate,
            calculation.InterestDue,
            calculation.TotalDue,
            loan.Status.ToString(),
            loan.Payments.Sum(payment => payment.InterestAmount),
            loan.Payments
                .OrderByDescending(payment => payment.PaidAtUtc)
                .Select(payment => new LoanPaymentResponse(
                    payment.Id,
                    payment.Type.ToString(),
                    payment.Amount,
                    payment.InterestAmount,
                    payment.PrincipalAmount,
                    payment.PaidAtUtc,
                    payment.ReceiptName))
                .ToList(),
            loan.Notes);
    }
}

public interface ILoanService
{
    Task<LoanResponse> CreateAsync(Guid accountId, LoanCreateRequest request, CancellationToken cancellationToken = default);
    Task<LoanResponse?> UpdateAsync(Guid accountId, Guid id, LoanCreateRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LoanResponse>> GetAllAsync(Guid accountId, CancellationToken cancellationToken = default);
    Task<LoanResponse> RegisterPaymentAsync(Guid accountId, Guid id, LoanPaymentRequest request, CancellationToken cancellationToken = default, LoanPaymentAttachment? receipt = null);
    Task<LoanPaymentAttachment?> GetPaymentReceiptAsync(Guid accountId, Guid id, Guid paymentId, CancellationToken cancellationToken = default);
}

public static class LoanCalculator
{
    private static readonly TimeZoneInfo LoansTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    internal static DateOnly BusinessDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, LoansTimeZone));

    internal static DateOnly DueDateInMonth(DateOnly month, int dueDay) =>
        new(month.Year, month.Month, Math.Min(dueDay, DateTime.DaysInMonth(month.Year, month.Month)));

    public static LoanCalculation Calculate(Loan loan, DateTime now)
    {
        var dueDate = loan.NextDueDate;
        if (loan.Status == LoanStatus.Paid)
        {
            var fullPayment = loan.Payments.FirstOrDefault(payment => payment.Type == LoanPaymentType.Full);
            return new LoanCalculation(dueDate, 0, fullPayment?.InterestAmount ?? 0, fullPayment?.Amount ?? loan.PrincipalAmount);
        }

        var today = BusinessDate(now);
        var daysLate = Math.Max(0, today.DayNumber - dueDate.DayNumber);
        var interestAlreadyPaid = today < new DateOnly(dueDate.Year, dueDate.Month, 1)
            && loan.Payments.Any(payment => payment.Type == LoanPaymentType.InterestOnly);
        var monthlyInterest = interestAlreadyPaid ? 0 : loan.PrincipalAmount * loan.MonthlyInterestRatePercent / 100m;
        var lateInterest = loan.LateDailyInterestAmount * daysLate;
        var interestDue = Math.Round(monthlyInterest + lateInterest, 2, MidpointRounding.AwayFromZero);
        return new LoanCalculation(dueDate, daysLate, interestDue, loan.PrincipalAmount + interestDue);
    }
}

public sealed record LoanCalculation(DateOnly DueDate, int DaysLate, decimal InterestDue, decimal TotalDue);
