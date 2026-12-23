using System.Globalization;
using System.Text.Json;
using MeuSecretario.Domain.Jobs;
using MeuSecretario.Domain.Whatsapp;

namespace MeuSecretario.UnitTests.Domain.Whatsapp;

/// <summary>Referência gerada pelo Python (whatsapp_sections/012d_contas_fixas.py): FixedBillsService, format_vencimentos_message e parse_checkin_response reais.</summary>
internal static class FixedBillsFixture
{
    private static readonly JsonElement Root = Load();

    public static IReadOnlyList<JsonElement> Cases(string section) => [.. Root.GetProperty(section).EnumerateArray()];

    public static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static decimal? Money(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null ? null : decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture);

    private static JsonElement Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "whatsapp-fixedbills-fixtures.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}

public class FixedBillsDomainTests
{
    private static FixedExpense Fixed(
        string description, decimal? amount, DateOnly? due = null, bool paid = false, int? month = null, string account = "Conta Corrente") =>
        new(description, amount, due, paid, month, account);

    [Fact]
    [Trait("AC", "012-401")]
    public void Fixed_ShowsPendingPaidAndNotDue_WithStatusByDateAndDecimalTotals_Deviation288()
    {
        var today = new DateOnly(2026, 10, 7);

        var text = FixedBillsMessages.Fixed(
        [
            Fixed("Aluguel", 1500m, new DateOnly(2026, 10, 5)),
            Fixed("Água", null, new DateOnly(2026, 10, 7)),
            Fixed("Luz", 0.14m, new DateOnly(2026, 10, 8)),
            Fixed("Gás", 0.10m, new DateOnly(2026, 10, 9)),
            Fixed("Internet", 99.9m, new DateOnly(2026, 10, 20)),
            Fixed("Netflix", 55.9m, new DateOnly(2026, 10, 3), account: "Cartão de Crédito"),
            Fixed("Academia", 80m, paid: true),
            Fixed("IPTU", 900m, month: 3),
        ], today);

        text.ShouldBe(
            "📋 *DESPESAS FIXAS - OUTUBRO/2026* 📋\n\n"
            + "⏳ *PENDENTES*\n\n"
            + "1. Aluguel\n   💰 R$ 1.500,00\n   🔴 ATRASADO (venceu 05/10)\n\n"
            + "2. Água\n   💰 valor variável\n   ⚠️ VENCE HOJE\n\n"
            + "3. Luz\n   💰 R$ 0,14\n   🟡 Vence em 1 dia\n\n"
            + "4. Gás\n   💰 R$ 0,10\n   🟡 Vence em 2 dias\n\n"
            + "5. Internet\n   💰 R$ 99,90\n   🟢 Vence 20/10\n\n"
            + "6. Netflix\n   💰 R$ 55,90\n   💳 Na fatura (03/10)\n\n"
            + "✅ *PAGAS*\n\n"
            + "1. Academia\n   💰 R$ 80,00\n\n"
            + "📆 *SEM VENCIMENTO NESTE MÊS*\n\n"
            + "1. IPTU\n   💰 R$ 900,00\n   Vence em Março\n\n"
            + "━━━━━━━━━━━━━━━━━━━━\n"
            + "💸 Total previsto: R$ 1.736,04\n"
            + "⏳ Falta pagar (previsto): R$ 1.656,04");
    }

    [Fact]
    [Trait("AC", "012-401")]
    public void Fixed_Nothing_Deviation288() =>
        FixedBillsMessages.Fixed([], new DateOnly(2026, 10, 7)).ShouldBe("📋 Você não tem despesas fixas cadastradas.");

    [Fact]
    [Trait("AC", "012-401")]
    public void Catalog_ListsOnlyExpenses_IncludingDaily_Deviation288()
    {
        var text = FixedBillsMessages.Catalog(
        [
            new CatalogBill("Café", 5, 1, null, "DIARIA", "Alimentação", "Conta Corrente", "Despesa"),
            new CatalogBill("Netflix", 55.9, 12, null, "MENSAL", "Lazer", "Cartão de Crédito", "Despesa"),
        ]);

        text.ShouldStartWith("📋 *TODAS AS SUAS DESPESAS* 📋\n\n*⏰ DIÁRIA*\n");
        text.ShouldContain("  • Café\n    R$ 5,00 · todo dia\n");
        text.ShouldContain("💳 *Cartão de Crédito:*\n  • Netflix\n");
        text.ShouldNotContain("Receitas");
        // 5 x 30 + 55,90
        text.ShouldContain("Total despesas mensais: R$ 205,90");
        FixedBillsMessages.Catalog([]).ShouldBe("📋 Você não tem despesas cadastradas.");
    }

    [Fact]
    [Trait("AC", "012-401")]
    public void Catalog_Total_UsesTheUnifiedBiweeklyFactor_Deviation285()
    {
        var text = FixedBillsMessages.Catalog(
        [
            new CatalogBill("Faxina", 200, 15, null, "QUINZENAL", "Casa", "Conta Corrente", "Despesa Essencial"),
            new CatalogBill("Aluguel", 1500, 5, null, "MENSAL", "Moradia", "Conta Corrente", "Despesa Essencial"),
        ]);

        // 1500 + 200 x 26/12 = 1.933,33
        text.ShouldContain("Total despesas mensais: R$ 1.933,33");
    }

    [Fact]
    [Trait("AC", "012-402")]
    public void DueDates_MatchTheFlaskText()
    {
        var cases = FixedBillsFixture.Cases("due");
        cases.Count.ShouldBeGreaterThan(30);
        foreach (var c in cases)
        {
            var bills = c.GetProperty("bills").EnumerateArray().Select(b => new DueBill(
                b.GetProperty("descricao").GetString()!, FixedBillsFixture.Money(b.GetProperty("valor")), b.GetProperty("dia").GetInt32(),
                b.GetProperty("nome_grupo").GetString()!)).ToList();
            var invoices = c.GetProperty("invoices").EnumerateArray().Select(i => new DueInvoice(
                i.GetProperty("nome_conta").GetString()!, FixedBillsFixture.Date(i.GetProperty("data_vencimento").GetString()!),
                FixedBillsFixture.Money(i.GetProperty("valor")) ?? 0m)).ToList();

            DueDatesMessage.Format(bills, invoices, c.GetProperty("period").GetString()!, FixedBillsFixture.Date(c.GetProperty("reference").GetString()!))
                .ShouldBe(c.GetProperty("text").GetString(), $"{c.GetProperty("label").GetString()} / {c.GetProperty("period").GetString()}");
        }
    }

    [Fact]
    [Trait("AC", "012-402")]
    public void DueDates_NothingToShow_NamesThePeriodInLowercase()
    {
        DueDatesMessage.Format([], [], DueDatesMessage.TomorrowPeriod, new DateOnly(2026, 10, 8)).ShouldBe("✅ Nenhuma conta vence amanhã!");
        DueDatesMessage.Format([], [], DueDatesMessage.WeekPeriod, new DateOnly(2026, 10, 7)).ShouldBe("✅ Nenhuma conta vence nos próximos 7 dias!");
    }

    [Fact]
    [Trait("AC", "012-403")]
    public void Overdue_Nothing_IsTheCheerfulSentence_Deviation288() =>
        OverdueMessage.Format([], [], new DateOnly(2026, 10, 7)).ShouldBe("✅ Você não tem despesas atrasadas! Tudo em dia! 🎉");

    [Fact]
    [Trait("AC", "012-403")]
    public void Overdue_ListsBillsAndInvoices_WithDaysLateAndTotal_Deviation288()
    {
        var text = OverdueMessage.Format(
            [
                new OverdueBill("Celular", 150m, new DateOnly(2026, 10, 2), TotalInstallments: 3, ExecutedInstallments: 1),
                new OverdueBill("Água", null, new DateOnly(2026, 10, 6)),
            ],
            [new DueInvoice("Inter", new DateOnly(2026, 10, 1), 100m)],
            new DateOnly(2026, 10, 7));

        text.ShouldBe(
            "🔴 *DESPESAS ATRASADAS* 🔴\n\n"
            + "*💰 Despesas:*\n"
            + "• Celular (2/3) - R$ 150,00\n  Venceu em 02/10/2026 (5 dias)\n"
            + "• Água - valor variável\n  Venceu em 06/10/2026 (1 dia)\n\n"
            + "*💳 Faturas:*\n"
            + "• Inter - R$ 100,00\n  Venceu em 01/10/2026 (6 dias)\n\n"
            + "*Total:* R$ 250,00");
    }

    private static readonly HashSet<string> Deviation210Messages = new(StringComparer.Ordinal) { "assim", "okay", "ok não", "não ok" };

    [Theory]
    [Trait("AC", "012-404")]
    [InlineData("assim", CheckinReplyKind.Invalid)]
    [InlineData("okay", CheckinReplyKind.Invalid)]
    [InlineData("joaquim", CheckinReplyKind.Invalid)]
    [InlineData("tokyo", CheckinReplyKind.Invalid)]
    [InlineData("ok não", CheckinReplyKind.Defer)]
    [InlineData("não ok", CheckinReplyKind.Defer)]
    [InlineData("não, ok", CheckinReplyKind.Defer)]
    [InlineData("ainda não", CheckinReplyKind.Defer)]
    [InlineData("ok", CheckinReplyKind.Full)]
    [InlineData("Ok!", CheckinReplyKind.Full)]
    [InlineData("sim, tudo certo", CheckinReplyKind.Full)]
    [InlineData("tudo pago", CheckinReplyKind.Full)]
    [InlineData("👍", CheckinReplyKind.Full)]
    [InlineData("1 e 3", CheckinReplyKind.Partial)]
    [InlineData("não sei", CheckinReplyKind.Defer)]
    public void Deviation210_WholeWordsAndDeferPriority(string message, CheckinReplyKind expected) =>
        CheckinReplyParser.Parse(message, 3).Kind.ShouldBe(expected);

    [Theory]
    [Trait("AC", "012-015")]
    [InlineData("valorizar", false)]
    [InlineData("o valor", true)]
    [InlineData("meus gastos", true)]
    [InlineData("os valores", true)]
    [InlineData("agendar", true)]
    [InlineData("reagendar", false)]
    [InlineData("1, 2", false)]
    public void Deviation210_EscapeKeywordsAreWholeWords(string message, bool expected) =>
        MessageIntent.HasEscapeKeyword(message).ShouldBe(expected);

    [Fact]
    [Trait("AC", "012-404")]
    public void CheckinReplyParser_MatchesTheFlask()
    {
        var cases = FixedBillsFixture.Cases("parse");
        cases.Count.ShouldBeGreaterThan(100);
        foreach (var c in cases)
        {
            var message = c.GetProperty("message").GetString()!;
            var total = c.GetProperty("total").GetInt32();

            // Desvio 210: o Flask confirmava tudo por trecho ("assim", "okay") ou com "ok" mesmo junto de "não"; ver Deviation210_*.
            if (Deviation210Messages.Contains(message))
            {
                continue;
            }

            var reply = CheckinReplyParser.Parse(message, total);
            var label = $"'{message}' / {total}";

            var expectedKind = c.GetProperty("kind").GetString();
            var kind = reply.Kind.ToString().ToLowerInvariant();
            kind.ShouldBe(expectedKind, label);
            var payload = c.GetProperty("payload");
            if (payload.ValueKind == JsonValueKind.Array)
            {
                reply.Indices.ShouldBe([.. payload.EnumerateArray().Select(e => e.GetInt32())], label);
            }
            else
            {
                reply.Text.ShouldBe(payload.GetString(), label);
            }
        }
    }

    [Fact]
    [Trait("AC", "012-404")]
    public void CheckinPaymentDate_MatchesTheFlask()
    {
        var cases = FixedBillsFixture.Cases("payment_dates");
        cases.Count.ShouldBeGreaterThan(100);
        foreach (var c in cases)
        {
            var real = c.GetProperty("real").GetString();
            var today = FixedBillsFixture.Date(c.GetProperty("today").GetString()!);
            var day = c.GetProperty("day").GetInt32();
            var expected = FixedBillsFixture.Date(c.GetProperty("date").GetString()!);

            // O dia 31 num mês curto não existe: o Flask só chega ao replace(day=...) quando 0 <= hoje.day - dia <= 1.
            CheckinReplyTexts.PaymentDate(real, day, today).ShouldBe(expected, $"{real} dia {day} hoje {today:yyyy-MM-dd}");
        }
    }

    [Fact]
    [Trait("AC", "012-404")]
    public void CheckinPaymentDate_NotAnIsoDate_Throws() =>
        Should.Throw<FormatException>(() => CheckinReplyTexts.PaymentDate("amanhã", 5, new DateOnly(2026, 10, 7)));

    [Fact]
    [Trait("AC", "012-404")]
    public void CheckinConfirmed_AllOrSome()
    {
        CheckinReplyTexts.Confirmed(["Aluguel", "Luz"], 2)
            .ShouldBe("✅ *Todas as 2 contas confirmadas!*\n\n• Aluguel\n• Luz\n\n💚 Transações registradas com sucesso!");
        CheckinReplyTexts.Confirmed(["Luz"], 3)
            .ShouldBe("✅ *1 conta(s) confirmada(s):*\n\n• Luz\n\n💚 Transações registradas com sucesso!");
    }

    [Theory]
    [InlineData("10 2", 12, new[] { 2, 10 })]
    [InlineData("3 1 3", 5, new[] { 1, 3 })]
    [Trait("AC", "012-404")]
    public void CheckinReplyParser_PartialIsDistinctAndAscending(string message, int total, int[] expected) =>
        CheckinReplyParser.Parse(message, total).Indices.ShouldBe(expected);
}
