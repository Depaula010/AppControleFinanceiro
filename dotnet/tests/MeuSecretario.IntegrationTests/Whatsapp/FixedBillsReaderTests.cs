using MeuSecretario.Domain.Whatsapp;
using MeuSecretario.Infrastructure.Whatsapp;
using MeuSecretario.IntegrationTests.Automation;
using MeuSecretario.IntegrationTests.Support;
using MeuSecretario.IntegrationTests.Transactions;

namespace MeuSecretario.IntegrationTests.Whatsapp;

/// <summary>SQL real das contas fixas e dos vencimentos do WhatsApp (spec 012 §6.d).</summary>
[Trait("Category", "Docker")]
public class FixedBillsReaderTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly DateOnly October1 = new(2026, 10, 1);
    private static readonly DateOnly October31 = new(2026, 10, 31);

    private AutomationEnv _env = default!;
    private FixedBillsReader _reader = default!;
    private int _user;
    private int _other;
    private int _account;

    public async Task InitializeAsync()
    {
        await postgres.ResetAsync();
        _env = new AutomationEnv(postgres);
        _reader = new FixedBillsReader(postgres.Connections);
        _user = await _env.SeedUserAsync();
        _other = await _env.SeedUserAsync("5511999990001", "outra-chave");
        _account = await _env.Data.InsertAccountAsync(_user, "Nubank");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<int> IncomeSubcategoryAsync() => _env.Data.ScalarAsync<int>(
        """
        SELECT s.id FROM subcategoria s
        JOIN macrocategoria m ON s.macro_id = m.id
        JOIN grupocategoria g ON m.grupo_id = g.id
        WHERE g.nome_grupo = 'Renda'
        ORDER BY s.id LIMIT 1
        """);

    private Task<IReadOnlyList<FixedExpense>> FixedAsync(DateOnly first, DateOnly last) =>
        _reader.ListFixedExpensesAsync(_user, first, last, CancellationToken.None);

    [Fact]
    [Trait("AC", "012-401")]
    public async Task FixedExpenses_PaidAndPending_WithoutInstallmentsOrIncomes_Deviation288()
    {
        var card = await _env.Data.InsertCardAsync(_user, "Inter", 10, 17);
        await _env.InsertScheduleAsync(_user, _account, "Luz", day: 20);
        await _env.InsertScheduleAsync(_user, _account, "Aluguel", day: 5, amount: 1500m);
        await _env.InsertScheduleAsync(_user, card, "Netflix", day: 12, amount: 55.9m);
        await _env.InsertScheduleAsync(_user, _account, "Salário", day: 5, amount: 5000m, subcategoryId: await IncomeSubcategoryAsync());
        await _env.InsertScheduleAsync(_user, _account, "Água", type: "LEMBRETE_VARIAVEL", day: 8, amount: null);
        await _env.InsertScheduleAsync(_user, _account, "Parcelado", type: "PARCELADO", total: 3, executed: 1, day: 6);
        await _env.InsertScheduleAsync(_user, _account, "Inativo", day: 7, active: false);
        await _env.InsertScheduleAsync(_user, _account, "IPTU", periodicity: "ANUAL", month: 3, day: 10);
        await _env.InsertScheduleAsync(_other, await _env.Data.InsertAccountAsync(_other, "Dela"), "Alheio", day: 9);
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-08", descricao: "Água");

        var expenses = await FixedAsync(October1, October31);

        expenses.Select(e => (e.Description, e.DueDate?.Day, e.Paid)).ShouldBe(
            [
                ("Aluguel", 5, false), ("Netflix", 12, false), ("Luz", 20, false),
                ("Água", (int?)null, true), ("IPTU", (int?)null, false),
            ]);
        expenses.Single(e => e.Description == "Netflix").AccountType.ShouldBe("Cartão de Crédito");
        expenses.Single(e => e.Description == "IPTU").Month.ShouldBe(3);
        expenses.Single(e => e.Description == "Água").Amount.ShouldBeNull();
    }

    [Fact]
    [Trait("AC", "012-401")]
    public async Task FixedExpenses_WeeklyPaidStaysPendingWhileThereIsAnotherOccurrence_Deviation288()
    {
        var weekly = await _env.InsertScheduleAsync(_user, _account, "Feira", periodicity: "SEMANAL", day: 1);
        await _env.Data.ExecuteAsync("UPDATE agendamentos SET data_inicio = DATE '2026-10-03' WHERE id = @weekly", new { weekly });

        (await FixedAsync(October1, October31)).Select(e => (e.DueDate, e.Paid)).ShouldBe([(new DateOnly(2026, 10, 3), false)]);

        var first = await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-03", descricao: "Feira");
        await _env.Data.ExecuteAsync("UPDATE transacoes SET agendamento_id = @weekly, competencia = DATE '2026-10-03' WHERE id = @first", new { weekly, first });

        // Já houve pagamento no mês, mas o de 10/10 ainda está pendente.
        (await FixedAsync(October1, October31)).Select(e => (e.DueDate, e.Paid)).ShouldBe([(new DateOnly(2026, 10, 10), true)]);

        var last = await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-31", descricao: "Feira");
        await _env.Data.ExecuteAsync("UPDATE transacoes SET agendamento_id = @weekly, competencia = DATE '2026-10-31' WHERE id = @last", new { weekly, last });

        (await FixedAsync(October1, October31)).Select(e => (e.DueDate, e.Paid)).ShouldBe([((DateOnly?)null, true)]);
    }

    private async Task<(string, DateOnly)[]> OverdueAsync(DateOnly today) =>
        [.. (await _reader.ListOverdueBillsAsync(_user, today, CancellationToken.None)).Select(b => (b.Description, b.DueDate))];

    [Fact]
    [Trait("AC", "012-403")]
    public async Task OverdueBills_FromOneDayLate_WithoutIncomesCardsOrPaid_Deviation288()
    {
        var card = await _env.Data.InsertCardAsync(_user, "Inter", 10, 17);
        await _env.InsertScheduleAsync(_user, _account, "Ontem", day: 6);
        await _env.InsertScheduleAsync(_user, _account, "Hoje", day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Cinco dias", day: 2);
        await _env.InsertScheduleAsync(_user, _account, "Vinte dias", day: 17, type: "LEMBRETE_VARIAVEL", amount: null);
        await _env.InsertScheduleAsync(_user, _account, "Salário", day: 6, subcategoryId: await IncomeSubcategoryAsync());
        await _env.InsertScheduleAsync(_user, card, "No cartão", day: 6);
        await _env.InsertScheduleAsync(_user, _account, "Paga", day: 6);
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-06", descricao: "Paga");
        foreach (var name in new[] { "Ontem", "Cinco dias", "Hoje", "Salário", "No cartão" })
        {
            await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-09-25", descricao: name);
        }

        (await OverdueAsync(D1007)).ShouldBe(
            [("Vinte dias", new DateOnly(2026, 9, 17)), ("Cinco dias", new DateOnly(2026, 10, 2)), ("Ontem", new DateOnly(2026, 10, 6))]);
    }

    [Fact]
    [Trait("AC", "012-403")]
    public async Task OverdueBills_LookBackThirtyDays_Deviation288()
    {
        await _env.InsertScheduleAsync(_user, _account, "Dia 23", day: 23);
        await _env.InsertScheduleAsync(_user, _account, "Anual de novembro", periodicity: "ANUAL", month: 11, day: 30);
        await _env.InsertScheduleAsync(_user, _account, "Dia 22", day: 22);
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-12-22", descricao: "Dia 22");

        // Hoje 23/12: o limite é 23/11; 22/11 fica de fora.
        (await OverdueAsync(new DateOnly(2026, 12, 23))).ShouldBe(
            [("Dia 23", new DateOnly(2026, 11, 23)), ("Anual de novembro", new DateOnly(2026, 11, 30))]);
    }

    [Fact]
    [Trait("AC", "012-403")]
    public async Task OverdueInvoices_OnlyPastDueWithValue_Deviation288()
    {
        var card = await _env.Data.InsertCardAsync(_user, "Inter", 10, 17);
        var yesterday = await _env.Data.InsertInvoiceAsync(card, "2026-10-06", "2026-09-29");
        await _env.Data.InsertInvoiceAsync(card, "2026-09-20", "2026-09-13");
        var today = await _env.Data.InsertInvoiceAsync(card, "2026-10-07", "2026-09-30");
        await _env.Data.InsertTransactionAsync(_user, card, valor: -100m, faturaId: yesterday, descricao: "Mercado");
        await _env.Data.InsertTransactionAsync(_user, card, valor: -100m, faturaId: today, descricao: "Cinema");

        var invoices = await _reader.ListOverdueInvoicesAsync(_user, D1007, CancellationToken.None);

        invoices.ShouldBe([new DueInvoice("Inter", new DateOnly(2026, 10, 6), 100m)]);
    }

    [Fact]
    [Trait("AC", "012-403")]
    public async Task OccurrencesBeforeTheStartDate_AreNeitherOverdueNorPending_Deviation288()
    {
        // Cadastrada hoje (23/12) com o dia 10 já passado: o primeiro vencimento é 10/01.
        var today = new DateOnly(2026, 12, 23);
        var gym = await _env.InsertScheduleAsync(_user, _account, "Academia", day: 10);
        await _env.Data.ExecuteAsync("UPDATE agendamentos SET data_inicio = DATE '2026-12-23' WHERE id = @gym", new { gym });

        (await OverdueAsync(today)).ShouldBeEmpty();
        var fixedExpenses = await FixedAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        fixedExpenses.Select(e => (e.Description, e.DueDate, e.Paid)).ShouldBe([("Academia", (DateOnly?)null, false)]);
    }

    [Fact]
    [Trait("AC", "012-401")]
    public async Task FixedExpenses_PaidBeforeTheStartDateStaysPaid_Deviation288()
    {
        var gym = await _env.InsertScheduleAsync(_user, _account, "Academia", day: 10);
        await _env.Data.ExecuteAsync("UPDATE agendamentos SET data_inicio = DATE '2026-10-23' WHERE id = @gym", new { gym });
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-23", descricao: "Academia");

        (await FixedAsync(October1, October31)).Select(e => (e.DueDate, e.Paid)).ShouldBe([((DateOnly?)null, true)]);
    }

    [Fact]
    [Trait("AC", "012-401")]
    public async Task Catalog_IncludesInstallments_OrderedByPeriodicityThenDay()
    {
        await _env.InsertScheduleAsync(_user, _account, "Mensal 10", day: 10);
        await _env.InsertScheduleAsync(_user, _account, "Anual", periodicity: "ANUAL", month: 3, day: 1);
        await _env.InsertScheduleAsync(_user, _account, "Semanal", periodicity: "SEMANAL", day: 2);
        await _env.InsertScheduleAsync(_user, _account, "Mensal 5", day: 5);
        await _env.InsertScheduleAsync(_user, _account, "Quinzenal", periodicity: "QUINZENAL", day: 15);
        await _env.InsertScheduleAsync(_user, _account, "Parcelado", type: "PARCELADO", total: 3, day: 1);
        await _env.InsertScheduleAsync(_user, _account, "Inativo", day: 1, active: false);
        await _env.InsertScheduleAsync(_other, await _env.Data.InsertAccountAsync(_other, "Dela"), "Alheio");
        await _env.InsertScheduleAsync(_user, _account, "Salário", day: 5, subcategoryId: await IncomeSubcategoryAsync());
        var generalIncome = await _env.Data.ScalarAsync<int>(
            """
            SELECT s.id FROM subcategoria s
            JOIN macrocategoria m ON s.macro_id = m.id
            JOIN grupocategoria g ON m.grupo_id = g.id
            WHERE g.nome_grupo = 'Geral' AND m.nome_macro = 'Receitas Gerais'
            ORDER BY s.id LIMIT 1
            """);
        await _env.InsertScheduleAsync(_user, _account, "Outra receita", day: 6, subcategoryId: generalIncome);

        var catalog = await _reader.ListCatalogAsync(_user, CancellationToken.None);

        catalog.Select(b => b.Description).ShouldBe(["Semanal", "Quinzenal", "Parcelado", "Mensal 5", "Mensal 10", "Anual"]);
        catalog.Single(b => b.Description == "Anual").Month.ShouldBe(3);
    }

    private static readonly DateOnly D1007 = new(2026, 10, 7);

    private async Task<string[]> DueNames(DateOnly start, DateOnly end) =>
        [.. (await _reader.ListDueBillsAsync(_user, start, end, CancellationToken.None)).Select(b => b.Description)];

    [Fact]
    [Trait("AC", "012-402")]
    public async Task DueBills_FilterByDateWindowAndAnnualMonth_AcrossTheMonthTurn()
    {
        await _env.InsertScheduleAsync(_user, _account, "Dia 3", day: 3);
        await _env.InsertScheduleAsync(_user, _account, "Dia 7", day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Dia 30", day: 30);
        await _env.InsertScheduleAsync(_user, _account, "Anual outubro", periodicity: "ANUAL", month: 10, day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Anual março", periodicity: "ANUAL", month: 3, day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Parcelado", type: "PARCELADO", total: 3, day: 7);

        // Desvio 270: o parcelado com parcela restante vence como as fixas.
        (await DueNames(D1007, D1007)).ShouldBe(["Dia 7", "Anual outubro", "Parcelado"]);
        (await DueNames(D1007, new DateOnly(2026, 10, 30))).ShouldBe(["Dia 7", "Anual outubro", "Parcelado", "Dia 30"]);
        (await DueNames(new DateOnly(2026, 10, 28), new DateOnly(2026, 11, 4))).ShouldBe(["Dia 30", "Dia 3"]);
    }

    [Fact]
    [Trait("AC", "012-402")]
    public async Task DueBills_DayThirtyOneFallsOnTheLastDayOfAShortMonth_Deviation280()
    {
        await _env.InsertScheduleAsync(_user, _account, "Dia 31", day: 31);

        (await DueNames(new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 29))).ShouldBeEmpty();
        var bills = await _reader.ListDueBillsAsync(_user, new DateOnly(2026, 11, 30), new DateOnly(2026, 11, 30), CancellationToken.None);
        bills.Select(b => (b.Description, b.Day)).ShouldBe([("Dia 31", 30)]);
        (await DueNames(new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 31))).ShouldBe(["Dia 31"]);
    }

    [Fact]
    [Trait("AC", "012-402")]
    public async Task DueBills_WeeklyBillAppearsInTheWeekItFallsDue_AndLeavesOncePaidByCompetence_Deviation280()
    {
        var weekly = await _env.InsertScheduleAsync(_user, _account, "Feira", periodicity: "SEMANAL", day: 1);
        await _env.Data.ExecuteAsync("UPDATE agendamentos SET data_inicio = DATE '2026-10-10' WHERE id = @weekly", new { weekly });

        // Vence sábado 10/10: aparece em "essa semana" de 07/10 a 14/10, mas não em "hoje" (07/10).
        (await DueNames(D1007, new DateOnly(2026, 10, 14))).ShouldBe(["Feira"]);
        (await DueNames(D1007, D1007)).ShouldBeEmpty();

        // Paga a ocorrência de 10/10 (competência): o próximo vencimento passa a ser 17/10.
        var paid = await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-10", descricao: "Feira");
        await _env.Data.ExecuteAsync("UPDATE transacoes SET agendamento_id = @weekly, competencia = DATE '2026-10-10' WHERE id = @paid", new { weekly, paid });
        (await DueNames(D1007, new DateOnly(2026, 10, 14))).ShouldBeEmpty();
        (await DueNames(new DateOnly(2026, 10, 15), new DateOnly(2026, 10, 22))).ShouldBe(["Feira"]);
    }

    [Fact]
    [Trait("AC", "012-402")]
    public async Task DueBills_PaidInTheReferenceMonth_ByDescription_OnlyByTheSameUser_Deviation161()
    {
        await _env.InsertScheduleAsync(_user, _account, "Pago por mim", day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Pago por outro", day: 7);
        await _env.InsertScheduleAsync(_user, _account, "Pago em setembro", day: 7);
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-10-02", descricao: "Pago por mim");
        await _env.Data.InsertTransactionAsync(_other, await _env.Data.InsertAccountAsync(_other, "Dela"), valor: -10m, data: "2026-10-02", descricao: "Pago por outro");
        await _env.Data.InsertTransactionAsync(_user, _account, valor: -10m, data: "2026-09-02", descricao: "Pago em setembro");

        // Desvio 161: a checagem de "já pago" filtra o usuário; a transação de outro usuário com a mesma descrição não esconde a conta
        // (o Flask a escondia e devolvia só "Pago em setembro").
        (await DueNames(D1007, D1007)).ShouldBe(["Pago por outro", "Pago em setembro"]);
    }

    [Fact]
    [Trait("AC", "012-402")]
    public async Task DueInvoices_AreOpenOnesOfTheUser_WithTheNetTotal_Deviation279()
    {
        var card = await _env.Data.InsertCardAsync(_user, "Inter", 10, 17);
        var other = await _env.Data.InsertCardAsync(_other, "Dela", 10, 17);
        var open = await _env.Data.InsertInvoiceAsync(card, "2026-10-10", "2026-10-03");
        await _env.Data.InsertInvoiceAsync(card, "2026-11-10", "2026-11-03");
        await _env.Data.InsertInvoiceAsync(card, "2026-10-11", "2026-10-04", "Paga");
        await _env.Data.InsertInvoiceAsync(other, "2026-10-10", "2026-10-03");
        await _env.Data.InsertTransactionAsync(_user, card, valor: -100m, faturaId: open, descricao: "Mercado");
        await _env.Data.InsertTransactionAsync(_user, card, valor: -50.5m, faturaId: open, descricao: "Cinema");
        await _env.Data.InsertTransactionAsync(_user, card, valor: 20m, faturaId: open, descricao: "Estorno");

        var invoices = await _reader.ListDueInvoicesAsync(_user, new DateOnly(2026, 10, 7), new DateOnly(2026, 10, 14), CancellationToken.None);

        invoices.ShouldBe([new DueInvoice("Inter", new DateOnly(2026, 10, 10), 130.5m)]);
    }
}
