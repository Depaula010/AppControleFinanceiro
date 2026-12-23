using System.Globalization;
using System.Text;
using MeuSecretario.Domain.Automation;

namespace MeuSecretario.Domain.Whatsapp;

/// <summary>Conta fixa que vence no período (<c>get_vencimentos_periodo</c>); valor nulo vale zero.</summary>
/// <remarks><c>TotalInstallments</c> só existe em <c>PARCELADO</c>; com ele a linha mostra a parcela da vez (desvio 269).</remarks>
public sealed record DueBill(string Description, decimal? Amount, int Day, string GroupName, int? TotalInstallments = null, int? ExecutedInstallments = null);

/// <summary>Fatura aberta que vence no período, com o valor das despesas lançadas nela.</summary>
public sealed record DueInvoice(string Card, DateOnly DueDate, decimal Value);

/// <summary>Texto de <c>Vencimentos Hoje</c>, <c>Vencimentos Amanhã</c> e <c>Vencimentos Essa Semana</c>.</summary>
public static class DueDatesMessage
{
    public const string TodayPeriod = "HOJE";

    public const string TomorrowPeriod = "AMANHÃ";

    public const string WeekPeriod = "NOS PRÓXIMOS 7 DIAS";

    private const string IncomeGroup = "Renda";

    public static string Nothing(string period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return $"✅ Nenhuma conta vence {period.ToLowerInvariant()}!";
    }

    public static string Format(IReadOnlyList<DueBill> bills, IReadOnlyList<DueInvoice> invoices, string period, DateOnly reference)
    {
        ArgumentNullException.ThrowIfNull(bills);
        ArgumentNullException.ThrowIfNull(invoices);
        if (bills.Count == 0 && invoices.Count == 0)
        {
            return Nothing(period);
        }

        var incomes = bills.Where(b => b.GroupName == IncomeGroup).ToList();
        var expenses = bills.Where(b => b.GroupName != IncomeGroup).ToList();

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"📋 *CONTAS QUE VENCEM {period}* ({reference:dd/MM})\n\n");

        if (incomes.Count > 0)
        {
            sb.Append("*💵 Receitas Previstas:*\n");
            AppendBills(sb, incomes);
            sb.Append('\n');
        }

        if (expenses.Count > 0)
        {
            sb.Append("*💰 Despesas Fixas:*\n");
            AppendBills(sb, expenses);
            sb.Append('\n');
        }

        if (invoices.Count > 0)
        {
            sb.Append("*💳 Faturas:*\n");
            foreach (var invoice in invoices)
            {
                sb.Append("• ").Append(invoice.Card).Append(" - ").Append(Brl(invoice.Value))
                    .Append(" (vence ").Append(invoice.DueDate.ToString("dd/MM", CultureInfo.InvariantCulture)).Append(")\n");
            }

            sb.Append('\n');
        }

        var totalIncomes = incomes.Sum(b => b.Amount ?? 0m);
        var totalExpenses = expenses.Sum(b => b.Amount ?? 0m);
        var totalInvoices = invoices.Sum(i => i.Value);

        if (incomes.Count > 0)
        {
            sb.Append("*Receitas:* ").Append(Brl(totalIncomes)).Append('\n');
        }

        if (expenses.Count > 0)
        {
            sb.Append("*Despesas:* ").Append(Brl(totalExpenses)).Append('\n');
        }

        if (invoices.Count > 0)
        {
            sb.Append("*Faturas:* ").Append(Brl(totalInvoices)).Append('\n');
        }

        return sb.Append("*Saldo Previsto:* ").Append(Brl(totalIncomes - totalExpenses - totalInvoices)).ToString();
    }

    private static void AppendBills(StringBuilder sb, List<DueBill> bills)
    {
        foreach (var bill in bills)
        {
            sb.Append("• ").Append(Bills.InstallmentLabel.Next(bill.Description, bill.ExecutedInstallments, bill.TotalInstallments)).Append(" - ").Append(Brl(bill.Amount ?? 0m))
                .Append(CultureInfo.InvariantCulture, $" (dia {bill.Day})\n");
        }
    }

    /// <summary><c>formatar_moeda(Decimal)</c>: o valor do banco tem duas casas, então passar por <see cref="double"/> não muda o texto.</summary>
    private static string Brl(decimal value) => MoneyText.Brl((double)value);
}

/// <summary>Despesa vencida e não paga (desvio 288).</summary>
public sealed record OverdueBill(string Description, decimal? Amount, DateOnly DueDate, int? TotalInstallments = null, int? ExecutedInstallments = null);

/// <summary>Texto de <c>Contas Atrasadas</c> (desvio 288): despesas e faturas vencidas, com os dias de atraso e o total.</summary>
public static class OverdueMessage
{
    public const string AllPaid = "✅ Você não tem despesas atrasadas! Tudo em dia! 🎉";

    public static string Format(IReadOnlyList<OverdueBill> bills, IReadOnlyList<DueInvoice> invoices, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(bills);
        ArgumentNullException.ThrowIfNull(invoices);
        if (bills.Count == 0 && invoices.Count == 0)
        {
            return AllPaid;
        }

        var sb = new StringBuilder("🔴 *DESPESAS ATRASADAS* 🔴\n\n");
        if (bills.Count > 0)
        {
            sb.Append("*💰 Despesas:*\n");
            foreach (var bill in bills)
            {
                sb.Append("• ").Append(Bills.InstallmentLabel.Next(bill.Description, bill.ExecutedInstallments, bill.TotalInstallments))
                    .Append(" - ").Append(bill.Amount is { } amount ? Brl(amount) : "valor variável").Append('\n');
                AppendDue(sb, bill.DueDate, today);
            }

            sb.Append('\n');
        }

        if (invoices.Count > 0)
        {
            sb.Append("*💳 Faturas:*\n");
            foreach (var invoice in invoices)
            {
                sb.Append("• ").Append(invoice.Card).Append(" - ").Append(Brl(invoice.Value)).Append('\n');
                AppendDue(sb, invoice.DueDate, today);
            }

            sb.Append('\n');
        }

        var total = bills.Sum(b => b.Amount ?? 0m) + invoices.Sum(i => i.Value);
        return sb.Append("*Total:* ").Append(Brl(total)).ToString();
    }

    private static void AppendDue(StringBuilder sb, DateOnly due, DateOnly today)
    {
        var days = today.DayNumber - due.DayNumber;
        sb.Append(CultureInfo.InvariantCulture, $"  Venceu em {due:dd/MM/yyyy} ({days} {(days == 1 ? "dia" : "dias")})\n");
    }

    private static string Brl(decimal value) => MoneyText.Brl((double)value);
}
