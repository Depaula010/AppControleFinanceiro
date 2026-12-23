using System.Globalization;
using System.Text;
using MeuSecretario.Domain.Automation;

namespace MeuSecretario.Domain.Whatsapp;

/// <summary>Despesa fixa do mês (desvio 288).</summary>
/// <param name="DueDate">Vencimento ainda não pago; <c>null</c> = nada pendente.</param>
/// <param name="Paid">Houve pagamento no mês.</param>
/// <param name="Month"><c>mes_execucao</c> (só anual).</param>
public sealed record FixedExpense(string Description, decimal? Amount, DateOnly? DueDate, bool Paid, int? Month, string AccountType);

/// <summary>Agendamento ativo do catálogo (<c>get_all_scheduled_bills</c>); <c>Periodicity</c> nulo vale <c>MENSAL</c>.</summary>
/// <remarks><c>TotalInstallments</c> só existe em <c>PARCELADO</c>; com ele a linha mostra as parcelas já pagas (desvio 269).</remarks>
public sealed record CatalogBill(
    string Description, double Amount, int Day, int? Month, string? Periodicity, string Category, string AccountType, string GroupName,
    int? TotalInstallments = null, int? ExecutedInstallments = null);

/// <summary>
/// Textos de <c>Consulta Contas Fixas</c> (desvio 288; somas em <see cref="decimal"/>) e <c>Consulta Todas Contas</c>
/// (<c>list_all_bills_formatted</c>, <c>fixed_bills_service.py</c>; valores em <see cref="double"/>, como o <c>float</c> do Python).
/// </summary>
public static class FixedBillsMessages
{
    public const string NoFixed = "📋 Você não tem despesas fixas cadastradas.";

    public const string NoCatalog = "📋 Você não tem despesas cadastradas.";

    private const string CardAccountType = "Cartão de Crédito";

    private static readonly string[] Months =
        ["", "Janeiro", "Fevereiro", "Março", "Abril", "Maio", "Junho", "Julho", "Agosto", "Setembro", "Outubro", "Novembro", "Dezembro"];

    private static readonly string[] CatalogOrder = ["DIARIA", "SEMANAL", "QUINZENAL", "MENSAL", "ANUAL"];

    /// <summary>Quanto cada periodicidade pesa no total mensal (o mesmo fator de <c>/api/bills/summary</c>); <c>ANUAL</c> fica de fora.</summary>
    private static double? MonthlyFactor(string period) => period switch
    {
        "MENSAL" => 1.0,
        "SEMANAL" => 4.33,
        "QUINZENAL" => (double)Bills.Periodicities.BiweeklyPerMonth,
        "DIARIA" => 30.0,
        _ => null,
    };

    private static string PeriodLabel(string period) => period switch
    {
        "DIARIA" => "⏰ DIÁRIA",
        "SEMANAL" => "🔄 SEMANAL",
        "QUINZENAL" => "🔄 QUINZENAL",
        "MENSAL" => "📅 MENSAL",
        "ANUAL" => "📆 ANUAL",
        _ => period,
    };

    /// <summary>"Outubro/2026" (<c>formatar_mes_ano_pt</c>).</summary>
    public static string MonthYear(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{Months[date.Month]}/{date.Year:0000}");

    public static string Fixed(IReadOnlyList<FixedExpense> expenses, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(expenses);
        if (expenses.Count == 0)
        {
            return NoFixed;
        }

        var pending = expenses.Where(e => e.DueDate is not null).ToList();
        var paid = expenses.Where(e => e.DueDate is null && e.Paid).ToList();
        var notDue = expenses.Where(e => e.DueDate is null && !e.Paid).ToList();

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"📋 *DESPESAS FIXAS - {MonthYear(today).ToUpperInvariant()}* 📋\n\n");
        AppendSection(sb, "⏳ *PENDENTES*", pending, e => Status(e, today));
        AppendSection(sb, "✅ *PAGAS*", paid, e => IsCard(e) ? "💳 Na fatura" : null);
        AppendSection(sb, "📆 *SEM VENCIMENTO NESTE MÊS*", notDue, NotDueNote);

        var remaining = pending.Sum(e => e.Amount ?? 0m);
        var total = remaining + paid.Sum(e => e.Amount ?? 0m);
        sb.Append("━━━━━━━━━━━━━━━━━━━━\n");
        sb.Append("💸 Total previsto: ").Append(Brl(total)).Append('\n');
        return sb.Append("⏳ Falta pagar (previsto): ").Append(Brl(remaining)).ToString();
    }

    public static string Catalog(IReadOnlyList<CatalogBill> bills)
    {
        ArgumentNullException.ThrowIfNull(bills);
        if (bills.Count == 0)
        {
            return NoCatalog;
        }

        var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        foreach (var bill in bills)
        {
            var period = string.IsNullOrEmpty(bill.Periodicity) ? "MENSAL" : bill.Periodicity;
            var item = new CatalogItem(Bills.InstallmentLabel.Paid(bill.Description, bill.ExecutedInstallments, bill.TotalInstallments), bill.Amount, Due(period, bill.Day, bill.Month));
            if (!groups.TryGetValue(period, out var group))
            {
                group = new Group();
                groups[period] = group;
            }

            if (bill.AccountType == CardAccountType)
            {
                group.Card.Add(item);
            }
            else
            {
                group.Expenses.Add(item);
            }
        }

        var sb = new StringBuilder("📋 *TODAS AS SUAS DESPESAS* 📋\n\n");
        double monthlyTotal = 0;
        foreach (var period in CatalogOrder)
        {
            if (!groups.TryGetValue(period, out var group))
            {
                continue;
            }

            var factor = MonthlyFactor(period);
            sb.Append('*').Append(PeriodLabel(period)).Append("*\n");
            sb.Append("─────────────────────\n");

            if (group.Expenses.Count > 0)
            {
                sb.Append("💸 *Despesas:*\n");
                foreach (var item in group.Expenses)
                {
                    AppendCatalog(sb, item);
                    monthlyTotal += factor is { } f ? item.Amount * f : 0;
                }

                sb.Append('\n');
            }

            if (group.Card.Count > 0)
            {
                sb.Append("💳 *Cartão de Crédito:*\n");
                foreach (var item in group.Card)
                {
                    AppendCatalog(sb, item);
                    monthlyTotal += factor is { } f ? item.Amount * f : 0;
                }

                sb.Append('\n');
            }

        }

        if (monthlyTotal != 0)
        {
            sb.Append("━━━━━━━━━━━━━━━━━━━━\n");
            sb.Append("💸 Total despesas mensais: ").Append(MoneyText.Brl(monthlyTotal)).Append('\n');
            sb.Append("_(semanais e quinzenais convertidas para média mensal; anuais ficam de fora)_");
        }

        return sb.ToString();
    }

    private static bool IsCard(FixedExpense expense) => expense.AccountType == CardAccountType;

    /// <summary>Status pela data do vencimento pendente; o cartão cobra sozinho na fatura, então nunca fica "atrasado".</summary>
    private static string Status(FixedExpense expense, DateOnly today)
    {
        var due = expense.DueDate!.Value;
        var date = due.ToString("dd/MM", CultureInfo.InvariantCulture);
        if (IsCard(expense))
        {
            return $"💳 Na fatura ({date})";
        }

        var remaining = due.DayNumber - today.DayNumber;
        return remaining switch
        {
            < 0 => $"🔴 ATRASADO (venceu {date})",
            0 => "⚠️ VENCE HOJE",
            1 => "🟡 Vence em 1 dia",
            <= 3 => string.Create(CultureInfo.InvariantCulture, $"🟡 Vence em {remaining} dias"),
            _ => $"🟢 Vence {date}",
        };
    }

    private static string? NotDueNote(FixedExpense expense)
    {
        var month = expense.Month is >= 1 and <= 12 ? $"Vence em {Months[expense.Month.Value]}" : null;
        if (!IsCard(expense))
        {
            return month;
        }

        return month is null ? "💳 Na fatura" : $"💳 Na fatura · {month}";
    }

    private static void AppendSection(StringBuilder sb, string title, List<FixedExpense> expenses, Func<FixedExpense, string?> note)
    {
        if (expenses.Count == 0)
        {
            return;
        }

        sb.Append(title).Append("\n\n");
        var index = 1;
        foreach (var expense in expenses)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{index++}. {expense.Description}\n")
                .Append("   💰 ").Append(expense.Amount is { } amount ? Brl(amount) : "valor variável").Append('\n');
            if (note(expense) is { } line)
            {
                sb.Append("   ").Append(line).Append('\n');
            }

            sb.Append('\n');
        }
    }

    /// <summary>O valor do banco tem duas casas, então passar por <see cref="double"/> na formatação não muda o texto.</summary>
    private static string Brl(decimal value) => MoneyText.Brl((double)value);

    private static string Due(string period, int day, int? month)
    {
        var dayText = day.ToString(CultureInfo.InvariantCulture);
        switch (period)
        {
            case "SEMANAL":
                return $"toda semana (dia {dayText})";
            case "QUINZENAL":
                return $"quinzenal (dia {dayText})";
            case "ANUAL":
                var name = month is { } m && m != 0
                    ? (m is >= 1 and <= 12 ? Months[m] : m.ToString(CultureInfo.InvariantCulture))
                    : "?";
                return $"{name}, dia {dayText}";
            case "DIARIA":
                return "todo dia";
            default:
                return $"dia {dayText}";
        }
    }

    private static void AppendCatalog(StringBuilder sb, CatalogItem item) =>
        sb.Append("  • ").Append(item.Description).Append('\n')
            .Append("    ").Append(MoneyText.Brl(item.Amount)).Append(" · ").Append(item.Due).Append('\n');

    private sealed record CatalogItem(string Description, double Amount, string Due);

    private sealed class Group
    {
        public List<CatalogItem> Expenses { get; } = [];

        public List<CatalogItem> Card { get; } = [];
    }
}
